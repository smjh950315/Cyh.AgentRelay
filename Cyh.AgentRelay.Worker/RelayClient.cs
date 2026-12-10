using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Cyh.AgentRelay.Worker;

internal record Binding(Guid Id, string CodexHostId, string CodexThreadId);
internal sealed record Dispatch(Guid Id, Guid RecipientTaskId, string CodexHostId, string CodexThreadId,
    string State, string Prompt, string? CodexTurnId);
internal sealed record Activity(Guid Id, string Kind, string ThreadId, string TurnId);

internal sealed class RelayClient : IDisposable
{
    private readonly HttpClient http;
    private readonly Settings settings;

    public RelayClient(Settings settings)
    {
        this.settings = settings;
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        if (settings.BypassCertificateValidation)
        {
            handler.ServerCertificateCustomValidationCallback = (request, _, _, _) =>
                Uri.Compare(request.RequestUri, settings.Api, UriComponents.SchemeAndServer,
                    UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;
        }
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri(settings.Api, $"api/v1/tasks/{settings.TaskId}/"), Timeout = settings.HttpTimeout,
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.DeviceToken);
        http.DefaultRequestHeaders.Add("X-Relay-Task-Token", settings.TaskToken);
    }

    public async Task CheckBinding(CancellationToken ct)
    {
        var task = await http.GetFromJsonAsync<Binding>(http.BaseAddress!.AbsoluteUri.TrimEnd('/'), ct);
        if (task?.Id != settings.TaskId || task.CodexHostId != settings.HostId || task.CodexThreadId != settings.ThreadId)
            throw new InvalidDataException("Task binding mismatch.");
    }

    public bool Matches(Dispatch row) => row.Id != Guid.Empty && row.RecipientTaskId == settings.TaskId &&
        row.CodexHostId == settings.HostId && row.CodexThreadId == settings.ThreadId;

    public async Task<Dispatch[]> List(string state, CancellationToken ct) =>
        await http.GetFromJsonAsync<Dispatch[]>($"codex/dispatches?state={state}&limit=20", ct)
            ?? throw new InvalidDataException("Invalid queue response.");

    public async Task<Dispatch> Read(Guid id, CancellationToken ct) =>
        Validate(await http.GetFromJsonAsync<Dispatch>($"codex/dispatches/{id}", ct), id);

    private Dispatch Validate(Dispatch? row, Guid id) =>
        row is not null && row.Id == id && Matches(row) ? row : throw new InvalidDataException("Dispatch mismatch.");

    public async Task<Dispatch> Claim(Entry entry, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync($"codex/dispatches/{entry.Id}/claim",
            new { entry.ClaimId, codexHostId = settings.HostId, codexThreadId = settings.ThreadId }, ct);
        response.EnsureSuccessStatusCode();
        var row = Validate(await response.Content.ReadFromJsonAsync<Dispatch>(ct), entry.Id);
        return row.State == "claimed" ? row : throw new InvalidDataException("Claim state mismatch.");
    }

    public async Task Result(Entry entry, string state, CancellationToken ct)
    {
        using var response = await http.PutAsJsonAsync($"codex/dispatches/{entry.Id}/result",
            new { entry.ClaimId, state, codexTurnId = entry.TurnId }, ct);
        response.EnsureSuccessStatusCode();
        var row = Validate(await response.Content.ReadFromJsonAsync<Dispatch>(ct), entry.Id);
        if (row.State != state || row.CodexTurnId != entry.TurnId)
            throw new InvalidDataException("Result receipt mismatch.");
    }

    public async Task Activity(Entry entry, Guid eventId, string kind, CancellationToken ct)
    {
        using var response = await http.PutAsJsonAsync($"codex/activity/{eventId}",
            new { kind, threadId = settings.ThreadId, entry.TurnId }, ct);
        response.EnsureSuccessStatusCode();
        var receipt = await response.Content.ReadFromJsonAsync<Activity>(ct);
        if (receipt?.Id != eventId || receipt.Kind != kind || receipt.ThreadId != settings.ThreadId ||
            receipt.TurnId != entry.TurnId)
            throw new InvalidDataException("Activity receipt mismatch.");
    }

    public void Dispose() => http.Dispose();
}

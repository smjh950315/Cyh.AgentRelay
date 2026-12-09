using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cyh.AgentRelay.Worker;

internal sealed class ApprovalRequiredException : IOException;
internal sealed class AppServer : IAsyncDisposable
{
    private readonly Process child;
    private readonly Settings settings;
    private readonly Dictionary<string, string> completions = [];
    private int nextId;

    public AppServer(Settings settings)
    {
        this.settings = settings;
        var start = new ProcessStartInfo(settings.Codex)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("app-server");
        if (settings.Transport == "proxy")
        {
            start.ArgumentList.Add("proxy");
            if (settings.Socket is { } socket)
            {
                start.ArgumentList.Add("--sock");
                start.ArgumentList.Add(socket);
            }
        }
        else
        {
            start.ArgumentList.Add("--listen");
            start.ArgumentList.Add("stdio://");
        }
        foreach (var key in start.Environment.Keys.Where(key =>
            key.StartsWith("RELAY_", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("Relay__", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        child = Process.Start(start) ?? throw new IOException("Codex failed to start.");
        child.BeginErrorReadLine(); // Drain stderr without recording conversation or credential data.
    }

    public async Task Initialize(CancellationToken ct)
    {
        await Call("initialize", new { clientInfo = new { name = "cyh_agentrelay", version = "1" } }, ct);
        await Send(new { method = "initialized" }, ct);
    }

    private async Task Send(object value, CancellationToken ct)
    {
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), ct);
        await child.StandardInput.FlushAsync(ct);
    }

    private async Task<JsonNode> Receive(CancellationToken ct)
    {
        var line = await child.StandardOutput.ReadLineAsync(ct) ?? throw new EndOfStreamException();
        var message = JsonNode.Parse(line) ?? throw new InvalidDataException("Invalid RPC message.");
        if (message["method"] is not null && message["id"] is not null)
            throw new ApprovalRequiredException();
        if ((string?)message["method"] == "turn/completed" && message["params"] is { } data &&
            (string?)data["threadId"] == settings.ThreadId && data["turn"] is { } turn &&
            (string?)turn["id"] is { } id && (string?)turn["status"] is { } status)
            completions[id] = status;
        return message;
    }

    private async Task<JsonNode> Call(string method, object parameters, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.RpcTimeout);
        var id = ++nextId;
        await Send(new { id, method, @params = parameters }, timeout.Token);
        while (true)
        {
            var message = await Receive(timeout.Token);
            if (message["id"]?.ToJsonString() == id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                return message["result"] ?? throw new InvalidDataException($"Codex rejected {method}.");
        }
    }

    public async Task<JsonNode> Thread(bool resume, bool history, CancellationToken ct)
    {
        var response = resume
            ? await Call("thread/resume", new { threadId = settings.ThreadId, excludeTurns = true }, ct)
            : await Call("thread/read", new { threadId = settings.ThreadId, includeTurns = history }, ct);
        var thread = response["thread"];
        return thread is not null && (string?)thread["id"] == settings.ThreadId
            ? thread : throw new InvalidDataException("Unexpected Codex thread.");
    }

    public static string Marker(Guid id) => $"[AgentRelay dispatch {id}]";
    public static bool Idle(JsonNode thread) => (string?)thread["status"]?["type"] == "idle";

    public async Task<string> Start(Guid dispatchId, string prompt, CancellationToken ct)
    {
        var reply = await Call("turn/start", new { threadId = settings.ThreadId,
            input = new[] { new { type = "text", text = Marker(dispatchId) + "\n\n" + prompt } } }, ct);
        var turn = (string?)reply["turn"]?["id"];
        return ValidId(turn) ? turn! : throw new InvalidDataException("Invalid turn ID.");
    }

    private static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 512;

    public static string? FindMarkedTurn(JsonNode history, Guid dispatchId)
    {
        if (history["turns"] is not JsonArray turns) return null;
        var prefix = Marker(dispatchId) + "\n\n";
        var matches = turns.OfType<JsonObject>().Where(turn =>
            turn["items"] is JsonArray items && items.OfType<JsonObject>().Any(item =>
                (string?)item["type"] == "userMessage" && item["content"] is JsonArray content &&
                content.OfType<JsonObject>().Any(part => (string?)part["type"] == "text" &&
                    ((string?)part["text"])?.StartsWith(prefix, StringComparison.Ordinal) == true)))
            .Select(turn => (string?)turn["id"]).ToArray();
        return matches.Length == 1 && ValidId(matches[0]) ? matches[0] : null;
    }

    public static string? FindOutcome(JsonNode history, string turnId) =>
        (string?)(history["turns"] as JsonArray)?.OfType<JsonObject>()
            .SingleOrDefault(turn => (string?)turn["id"] == turnId)?["status"];

    public async Task<string> Wait(string turnId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.TurnTimeout);
        while (true)
        {
            if (completions.Remove(turnId, out var outcome)) return outcome;
            await Receive(timeout.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            child.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!child.HasExited) child.Kill(); }
        }
        finally { child.Dispose(); }
    }
}

namespace Cyh.AgentRelay.Worker;

internal sealed class Settings
{
    public required Uri Api { get; init; }
    public required Guid TaskId { get; init; }
    public required string HostId { get; init; }
    public required string ThreadId { get; init; }
    public required string DeviceToken { get; init; }
    public required string TaskToken { get; init; }
    public required bool Once { get; init; }
    public Guid? AckId { get; init; }
    public bool CheckOnly { get; init; }
    public bool BypassCertificateValidation { get; init; }

    public string Codex { get; } = Env("RELAY_CODEX_EXECUTABLE") ?? "codex";
    public string Transport { get; } = Env("RELAY_CODEX_TRANSPORT") ?? "proxy";
    public string? Socket { get; } = Env("RELAY_CODEX_SOCKET");
    public string StateRoot { get; } = Env("RELAY_STATE_DIR") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cyh.AgentRelay", "Worker");
    public TimeSpan Poll { get; } = Seconds("RELAY_POLL_SECONDS", 10);
    public TimeSpan HttpTimeout { get; } = Seconds("RELAY_HTTP_TIMEOUT_SECONDS", 15);
    public TimeSpan RpcTimeout { get; } = Seconds("RELAY_APP_TIMEOUT_SECONDS", 30);
    public TimeSpan TurnTimeout { get; } = Seconds("RELAY_TURN_TIMEOUT_SECONDS", 300);

    private static string? Env(string key) => Environment.GetEnvironmentVariable(key);
    private static string Required(string key) =>
        Env(key) is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException(key);
    private static TimeSpan Seconds(string key, int fallback) => Env(key) is not { } value
        ? TimeSpan.FromSeconds(fallback)
        : int.TryParse(value, out var seconds) && seconds is >= 1 and <= 86400
            ? TimeSpan.FromSeconds(seconds) : throw new ArgumentException(key);

    private static bool IsLoopback(Uri uri) => uri.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        System.Net.IPAddress.TryParse(uri.IdnHost, out var address) && System.Net.IPAddress.IsLoopback(address);

    private static bool IsToken(string token) => token.Length == 43 &&
        token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static Settings Load(bool once, IConfiguration configuration, Guid? ackId = null, bool checkOnly = false)
    {
        var url = new Uri(Required("RELAY_API_URL").TrimEnd('/') + "/", UriKind.Absolute);
        if ((url.Scheme != "https" && !(url.Scheme == "http" && IsLoopback(url))) ||
            url.UserInfo.Length + url.Query.Length + url.Fragment.Length != 0 || url.Host.Length == 0)
            throw new ArgumentException("RELAY_API_URL");

        var settings = new Settings
        {
            Api = url, TaskId = Guid.Parse(Required("RELAY_TASK_ID")), Once = once, AckId = ackId, CheckOnly = checkOnly,
            BypassCertificateValidation = bool.Parse(configuration["Relay:BypassCertificateValidation"] ?? "false"),
            HostId = Required("RELAY_CODEX_HOST_ID"), ThreadId = Required("RELAY_CODEX_THREAD_ID"),
            DeviceToken = Required("RELAY_DEVICE_TOKEN"), TaskToken = Required("RELAY_TASK_TOKEN"),
        };
        if (!IsToken(settings.DeviceToken) || !IsToken(settings.TaskToken) || settings.TaskId == Guid.Empty ||
            (ackId.HasValue && settings.Transport != "stdio") || settings.Transport is not ("stdio" or "proxy") ||
            (settings.Socket is not null && (settings.Transport != "proxy" || !Path.IsPathFullyQualified(settings.Socket))) ||
            !Path.IsPathFullyQualified(settings.StateRoot))
            throw new ArgumentException("Invalid worker binding or state directory.");
        return settings;
    }
}

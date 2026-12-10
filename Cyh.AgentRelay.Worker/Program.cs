using Cyh.AgentRelay.Worker;

Guid? ackId = null;
bool checkOnly = args is ["--check-stdio", _];
if (args is ["--once", "--stdio-ack", _] || checkOnly)
{
    if (!Guid.TryParseExact(args[^1], "D", out var id) || id == Guid.Empty)
    {
        Console.Error.WriteLine("Expected a nonempty dispatch UUID.");
        return 2;
    }
    ackId = id;
}
else if (args is not ([] or ["--once"]))
{
    Console.Error.WriteLine("Usage: Cyh.AgentRelay.Worker [--once | --check-stdio ID | --once --stdio-ack ID]");
    return 2;
}

try
{
    var builder = Host.CreateApplicationBuilder();
    builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables();
    var settings = Settings.Load(args.Length > 0, builder.Configuration, ackId, checkOnly);
    builder.Services.AddSingleton(settings);
    builder.Services.AddSingleton<RelayClient>();
    builder.Services.AddSingleton<Journal>();
    builder.Services.AddHostedService<DispatchWorker>();
    using var host = builder.Build();
    await host.RunAsync();
    return Environment.ExitCode;
}
catch (Exception error) when (error is ArgumentException or FormatException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Worker configuration or journal initialization failed ({error.GetType().Name}).");
    return 2;
}

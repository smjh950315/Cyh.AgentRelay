using Cyh.AgentRelay.Worker;

if (args is not ([] or ["--once"]))
{
    Console.Error.WriteLine("Usage: Cyh.AgentRelay.Worker [--once]");
    return 2;
}

try
{
    var builder = Host.CreateApplicationBuilder();
    builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables();
    var settings = Settings.Load(args.Length == 1, builder.Configuration);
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

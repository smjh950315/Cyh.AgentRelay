using Cyh.AgentRelay.Api.Relay;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;

namespace Cyh.AgentRelay.Api
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true);
            if (args.Length > 0)
            {
                builder.Configuration.AddCommandLine(args);
            }
            builder.Configuration.AddEnvironmentVariables();

            // Add services to the container.
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton(new RelayIdentity(builder.Configuration));
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(
                builder.Configuration.GetConnectionString("AgentRelay") ??
                    throw new InvalidOperationException("ConnectionStrings:AgentRelay is required.")));
            builder.Services.AddSingleton<RelayStore>();


            var app = builder.Build();

            // Configure the HTTP request pipeline.

            var pathBase = app.Configuration["PathBase"]?.Trim().TrimEnd('/');
            if (!string.IsNullOrEmpty(pathBase))
            {
                app.UseForwardedHeaders(new ForwardedHeadersOptions
                {
                    ForwardedHeaders = ForwardedHeaders.XForwardedProto
                });
                app.UsePathBase(pathBase);
            }
            // remove the https redirection due to reverse proxy
            //app.UseHttpsRedirection();
            app.UseRouting();

            app.UseAuthorization();

            var summaries = new[]
            {
                "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
            };

            app.MapGet("/weatherforecast", (HttpContext httpContext) =>
            {
                var forecast = Enumerable.Range(1, 5).Select(index =>
                    new WeatherForecast
                    {
                        Date = DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
                        TemperatureC = Random.Shared.Next(-20, 55),
                        Summary = summaries[Random.Shared.Next(summaries.Length)]
                    })
                    .ToArray();
                return forecast;
            });

            app.MapRelay();
            app.Run();
        }
    }
}

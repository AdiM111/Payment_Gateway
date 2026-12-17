using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PaymentGateway.Application.Interfaces;
using Serilog;
using Serilog.Formatting.Compact;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Shared structured Serilog enrichers, secret destructuring, bounded log buffer sink,
/// and rolling NDJSON file sink for PaymentGateway.API and PaymentGateway.Worker.
/// </summary>
public static class SerilogSetup
{
    public static void ApplyGatewayObservability(
        LoggerConfiguration loggerConfiguration,
        IConfiguration configuration,
        IServiceProvider services,
        IHostEnvironment environment,
        string applicationName)
    {
        var obsOptions = configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>()
            ?? new ObservabilityOptions();

        loggerConfiguration
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", applicationName)
            .Enrich.WithProperty("Environment", environment.EnvironmentName)
            .Destructure.With<SensitiveDataDestructuringPolicy>();

        var logStore = services.GetService<IApplicationLogStore>();
        if (logStore is not null)
        {
            loggerConfiguration.WriteTo.Sink(
                new SanitizingApplicationLogSink(logStore, applicationName, environment.EnvironmentName));
        }

        if (obsOptions.EnableFileLogging && !environment.IsEnvironment("Testing"))
        {
            TryAddRollingJsonFileSink(loggerConfiguration, obsOptions, applicationName);
        }
    }

    private static void TryAddRollingJsonFileSink(
        LoggerConfiguration loggerConfiguration,
        ObservabilityOptions options,
        string applicationName)
    {
        try
        {
            var baseDir = Path.IsPathRooted(options.LogDirectory)
                ? options.LogDirectory
                : Path.Combine(Directory.GetCurrentDirectory(), options.LogDirectory);

            Directory.CreateDirectory(baseDir);
            var prefix = applicationName.Contains("Worker", StringComparison.OrdinalIgnoreCase)
                ? "worker"
                : "api";
            var path = Path.Combine(baseDir, $"{prefix}-.ndjson");

            loggerConfiguration.WriteTo.File(
                formatter: new CompactJsonFormatter(),
                path: path,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: Math.Max(1_048_576, options.LogFileSizeLimitBytes),
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: Math.Clamp(options.LogRetentionDays, 1, 90),
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Read-only container or restricted path falls back gracefully to console + memory store
        }
    }
}

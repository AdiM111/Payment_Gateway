namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Configuration options governing local API performance thresholds, structured file log retention,
/// database slow-query thresholds, and optional OpenTelemetry OTLP export.
/// </summary>
public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    public string ServiceName { get; set; } = "PaymentGateway";

    public double SlowRequestThresholdMs { get; set; } = 500;

    public double SlowQueryThresholdMs { get; set; } = 250;

    public int MaxBufferedLogEntries { get; set; } = 1000;

    public bool EnableFileLogging { get; set; } = true;

    public string LogDirectory { get; set; } = "logs";

    public int LogRetentionDays { get; set; } = 14;

    public long LogFileSizeLimitBytes { get; set; } = 10 * 1024 * 1024;

    public string? OtlpEndpoint { get; set; }

    public bool EnableConsoleJsonFormatting { get; set; }
}

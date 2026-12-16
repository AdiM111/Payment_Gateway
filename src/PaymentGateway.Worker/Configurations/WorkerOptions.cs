namespace PaymentGateway.Worker.Configurations;

/// <summary>
/// Configuration settings for background worker polling, batch sizing, and reconciliation intervals.
/// </summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    public int HeartbeatIntervalSeconds { get; init; } = 30;

    public int OutboxPollIntervalSeconds { get; init; } = 5;

    public int DeliveryPollIntervalSeconds { get; init; } = 5;

    public int ReconciliationPollIntervalSeconds { get; init; } = 30;

    public int BatchSize { get; init; } = 25;
}

namespace PaymentGateway.PerformanceTests.Models;

public sealed class PerfConfig
{
    public string SqlServerConnectionTemplate { get; set; } =
        "Server=localhost;Database={0};Integrated Security=True;TrustServerCertificate=True;";

    public string ReportOutputDirectory { get; set; } = "perf/results";

    public SeedDataConfig SeedData { get; set; } = new();

    public LoadLevelsConfig Levels { get; set; } = new();

    public WorkerBenchConfig Workers { get; set; } = new();
}

public sealed class SeedDataConfig
{
    public int MerchantCount { get; set; } = 12;

    public int PaymentsPerMerchant { get; set; } = 40;

    public int RefundsPerMerchant { get; set; } = 8;

    public int AuditEntriesPerMerchant { get; set; } = 15;
}

public sealed class LoadLevelsConfig
{
    public int BaselineVirtualUsers { get; set; } = 2;

    public int BaselineDurationSeconds { get; set; } = 6;

    public int LoadVirtualUsers { get; set; } = 16;

    public int LoadDurationSeconds { get; set; } = 12;

    public int[] StressStagesVirtualUsers { get; set; } = [10, 30, 60];

    public int StressStageDurationSeconds { get; set; } = 5;

    public int SpikeWarmupVirtualUsers { get; set; } = 5;

    public int SpikePeakVirtualUsers { get; set; } = 60;

    public int SpikeStageDurationSeconds { get; set; } = 4;

    public int EnduranceVirtualUsers { get; set; } = 20;

    public int EnduranceDurationSeconds { get; set; } = 20;

    public int RecoveryLowVirtualUsers { get; set; } = 4;

    public int RecoveryBurstRequests { get; set; } = 40;

    public int RecoverySettleSeconds { get; set; } = 5;
}

public sealed class WorkerBenchConfig
{
    public int BatchSize { get; set; } = 50;

    public int OutboxJobCount { get; set; } = 150;

    public int WebhookDeliveryJobCount { get; set; } = 100;

    public int ReconciliationJobCount { get; set; } = 80;
}

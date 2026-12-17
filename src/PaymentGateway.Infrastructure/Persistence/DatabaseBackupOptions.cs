namespace PaymentGateway.Infrastructure.Persistence;

public sealed class DatabaseBackupOptions
{
    public const string SectionName = "DatabaseBackup";

    public string? BackupDirectory { get; set; }

    public bool UseCompression { get; set; } = true;

    public bool VerifyAfterBackup { get; set; } = true;

    public int RetentionDays { get; set; } = 7;

    public int MinimumRetainedFullBackups { get; set; } = 2;

    public int BackupTimeoutSeconds { get; set; } = 300;

    public bool EnableScheduledBackups { get; set; }

    public int ScheduledFullIntervalHours { get; set; } = 24;

    public int ScheduledDifferentialIntervalHours { get; set; } = 6;

    public int ScheduledLogIntervalMinutes { get; set; } = 15;
}

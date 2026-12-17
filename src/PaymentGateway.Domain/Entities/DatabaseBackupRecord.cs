namespace PaymentGateway.Domain.Entities;

public enum DatabaseBackupType
{
    Full = 0,
    Differential = 1,
    TransactionLog = 2
}

public enum DatabaseBackupStatus
{
    InProgress = 0,
    Succeeded = 1,
    Verified = 2,
    Failed = 3,
    VerificationFailed = 4
}

/// <summary>
/// Tracks database backup executions, verification outcomes, file locations, and LSN metadata.
/// Never stores SQL Server credentials or connection strings.
/// </summary>
public sealed class DatabaseBackupRecord
{
    public Guid Id { get; private set; }

    public string DatabaseName { get; private set; } = string.Empty;

    public DatabaseBackupType BackupType { get; private set; }

    public string RecoveryModel { get; private set; } = string.Empty;

    public DatabaseBackupStatus Status { get; private set; }

    public string FilePath { get; private set; } = string.Empty;

    public long? FileSizeBytes { get; private set; }

    public bool IsCompressed { get; private set; }

    public bool IsChecksumVerified { get; private set; }

    public string? FirstLsn { get; private set; }

    public string? LastLsn { get; private set; }

    public string? CheckpointLsn { get; private set; }

    public string? DatabaseBackupLsn { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public long? DurationMs { get; private set; }

    public string TriggeredBy { get; private set; } = string.Empty;

    public string? FailureSummary { get; private set; }

    private DatabaseBackupRecord()
    {
    }

    public static DatabaseBackupRecord Start(
        string databaseName,
        DatabaseBackupType backupType,
        string recoveryModel,
        string filePath,
        bool isCompressed,
        string triggeredBy,
        DateTimeOffset utcNow)
    {
        return new DatabaseBackupRecord
        {
            Id = Guid.NewGuid(),
            DatabaseName = databaseName.Trim(),
            BackupType = backupType,
            RecoveryModel = recoveryModel.Trim(),
            Status = DatabaseBackupStatus.InProgress,
            FilePath = filePath.Trim(),
            IsCompressed = isCompressed,
            StartedAtUtc = utcNow,
            TriggeredBy = string.IsNullOrWhiteSpace(triggeredBy) ? "system" : triggeredBy.Trim()
        };
    }

    public void MarkCompleted(
        bool verified,
        long? fileSizeBytes,
        string? firstLsn,
        string? lastLsn,
        string? checkpointLsn,
        string? databaseBackupLsn,
        DateTimeOffset completedAtUtc,
        long durationMs)
    {
        Status = verified ? DatabaseBackupStatus.Verified : DatabaseBackupStatus.Succeeded;
        IsChecksumVerified = verified;
        FileSizeBytes = fileSizeBytes;
        FirstLsn = firstLsn;
        LastLsn = lastLsn;
        CheckpointLsn = checkpointLsn;
        DatabaseBackupLsn = databaseBackupLsn;
        CompletedAtUtc = completedAtUtc;
        DurationMs = Math.Max(0, durationMs);
        FailureSummary = null;
    }

    public void MarkVerificationFailed(string reason, long? fileSizeBytes, DateTimeOffset completedAtUtc, long durationMs)
    {
        Status = DatabaseBackupStatus.VerificationFailed;
        IsChecksumVerified = false;
        FileSizeBytes = fileSizeBytes;
        CompletedAtUtc = completedAtUtc;
        DurationMs = Math.Max(0, durationMs);
        FailureSummary = Truncate(reason, 1000);
    }

    public void MarkFailed(string reason, DateTimeOffset completedAtUtc, long durationMs)
    {
        Status = DatabaseBackupStatus.Failed;
        IsChecksumVerified = false;
        CompletedAtUtc = completedAtUtc;
        DurationMs = Math.Max(0, durationMs);
        FailureSummary = Truncate(reason, 1000);
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Backup operation failed.";
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}

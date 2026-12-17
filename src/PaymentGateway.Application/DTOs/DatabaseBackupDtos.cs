using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Application.DTOs;

public sealed record DatabaseCapabilitiesDto(
    string Edition,
    string ProductVersion,
    string DatabaseName,
    string RecoveryModel,
    string DatabaseState,
    bool SupportsCompression,
    bool SupportsDifferentialBackup,
    bool SupportsTransactionLogBackup,
    string EffectiveBackupDirectory,
    decimal TotalDataSizeMb,
    decimal TotalLogSizeMb,
    DateTimeOffset? LatestFullBackupAtUtc,
    DateTimeOffset? LatestDifferentialBackupAtUtc,
    DateTimeOffset? LatestLogBackupAtUtc);

public sealed record DatabaseBackupRecordDto(
    Guid Id,
    string DatabaseName,
    string BackupType,
    string RecoveryModel,
    string Status,
    string FilePath,
    long? FileSizeBytes,
    bool IsCompressed,
    bool IsChecksumVerified,
    string? FirstLsn,
    string? LastLsn,
    string? CheckpointLsn,
    string? DatabaseBackupLsn,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    long? DurationMs,
    string TriggeredBy,
    string? FailureSummary);

public sealed record BackupVerificationResultDto(
    string FilePath,
    bool IsValid,
    string? BackupType,
    string? DatabaseName,
    string? RecoveryModel,
    string? CheckpointLsn,
    string? FirstLsn,
    string? LastLsn,
    DateTimeOffset? BackupFinishDateUtc,
    long? BackupSizeBytes,
    string Message);

public sealed record IsolatedRestoreVerificationRequest(
    string FullBackupPath,
    string? DifferentialBackupPath = null,
    IReadOnlyCollection<string>? LogBackupPaths = null,
    DateTimeOffset? StopAtUtc = null);

public sealed record IsolatedRestoreVerificationResultDto(
    string RestoredDatabaseName,
    bool Succeeded,
    bool DbccCheckPassed,
    string? ExpectedMigrationId,
    string? RestoredLatestMigrationId,
    IReadOnlyDictionary<string, long> VerifiedTableCounts,
    long DurationMs,
    string Message);

public sealed record BackupRetentionPruneResultDto(
    int EvaluatedFiles,
    int DeletedFiles,
    int RetainedFiles,
    long FreedBytes,
    IReadOnlyCollection<string> DeletedPaths);

public sealed record CreateDatabaseBackupRequest(
    DatabaseBackupType BackupType = DatabaseBackupType.Full);

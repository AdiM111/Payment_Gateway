using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Manages native SQL Server database backups, verification, retention pruning, and isolated restore testing.
/// </summary>
public interface IDatabaseBackupService
{
    Task<DatabaseCapabilitiesDto> GetCapabilitiesAsync(CancellationToken cancellationToken = default);

    Task<DatabaseBackupRecordDto> CreateBackupAsync(
        DatabaseBackupType backupType,
        string triggeredBy,
        CancellationToken cancellationToken = default);

    Task<BackupVerificationResultDto> VerifyBackupFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<IsolatedRestoreVerificationResultDto> TestRestoreToIsolatedDatabaseAsync(
        IsolatedRestoreVerificationRequest request,
        CancellationToken cancellationToken = default);

    Task<BackupRetentionPruneResultDto> PruneExpiredBackupsAsync(
        CancellationToken cancellationToken = default);

    Task<PagedResult<DatabaseBackupRecordDto>> ListBackupHistoryAsync(
        PageRequest pageRequest,
        CancellationToken cancellationToken = default);
}

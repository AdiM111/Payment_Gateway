using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Persistence;

/// <summary>
/// Implements SQL Server native Full, Differential, and Transaction Log backups with cross-process app locking,
/// RESTORE VERIFYONLY checksum verification, backup-chain-safe retention pruning, and isolated restore validation.
/// Never logs connection strings or alters database recovery models implicitly.
/// </summary>
public sealed class SqlServerDatabaseBackupService : IDatabaseBackupService
{
    private static readonly string[] CriticalVerificationTables =
    [
        "Merchants",
        "ApiCredentials",
        "Payments",
        "PaymentAttempts",
        "Refunds",
        "IdempotencyRecords",
        "ProviderEvents",
        "MerchantWebhookEndpoints",
        "WebhookDeliveries",
        "OutboxMessages",
        "AuditEntries",
        "AdminUsers",
        "DatabaseBackupRecords"
    ];

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IHostEnvironment _environment;
    private readonly IOptionsMonitor<DatabaseBackupOptions> _options;
    private readonly ILogger<SqlServerDatabaseBackupService> _logger;

    public SqlServerDatabaseBackupService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        ICorrelationContext correlationContext,
        IHostEnvironment environment,
        IOptionsMonitor<DatabaseBackupOptions> options,
        ILogger<SqlServerDatabaseBackupService> logger)
    {
        _dbContext = dbContext;
        _clock = clock;
        _correlationContext = correlationContext;
        _environment = environment;
        _options = options;
        _logger = logger;
    }

    public async Task<DatabaseCapabilitiesDto> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        var baseConnString = RequireSqlConnectionString();
        await using var conn = new SqlConnection(baseConnString);
        await conn.OpenAsync(cancellationToken);

        var metadata = await ReadServerAndDatabaseMetadataAsync(conn, cancellationToken);
        var (dataMb, logMb) = await ReadDatabaseFileSizesAsync(conn, cancellationToken);
        var backupDir = ResolveBackupDirectory(_options.CurrentValue.BackupDirectory, metadata.DefaultBackupPath);

        var latestByType = await _dbContext.DatabaseBackupRecords
            .AsNoTracking()
            .Where(b => b.DatabaseName == metadata.DatabaseName &&
                        (b.Status == DatabaseBackupStatus.Succeeded || b.Status == DatabaseBackupStatus.Verified))
            .GroupBy(b => b.BackupType)
            .Select(g => new { Type = g.Key, Latest = g.Max(x => (DateTimeOffset?)x.StartedAtUtc) })
            .ToListAsync(cancellationToken);

        return new DatabaseCapabilitiesDto(
            metadata.Edition,
            metadata.ProductVersion,
            metadata.DatabaseName,
            metadata.RecoveryModel,
            metadata.DatabaseState,
            metadata.SupportsCompression,
            SupportsDifferentialBackup: true,
            SupportsTransactionLogBackup: SupportsLogBackup(metadata.RecoveryModel),
            backupDir,
            dataMb,
            logMb,
            latestByType.FirstOrDefault(x => x.Type == DatabaseBackupType.Full)?.Latest,
            latestByType.FirstOrDefault(x => x.Type == DatabaseBackupType.Differential)?.Latest,
            latestByType.FirstOrDefault(x => x.Type == DatabaseBackupType.TransactionLog)?.Latest);
    }

    public async Task<DatabaseBackupRecordDto> CreateBackupAsync(
        DatabaseBackupType backupType,
        string triggeredBy,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        var timeoutSeconds = Math.Clamp(opts.BackupTimeoutSeconds, 30, 3600);
        var baseConnString = RequireSqlConnectionString();

        await using var lockConn = new SqlConnection(baseConnString);
        await lockConn.OpenAsync(cancellationToken);

        var metadata = await ReadServerAndDatabaseMetadataAsync(lockConn, cancellationToken);
        if (!string.Equals(metadata.DatabaseState, "ONLINE", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(
                "database_not_online",
                $"Database '{metadata.DatabaseName}' is in state '{metadata.DatabaseState}' and cannot be backed up.");
        }

        if (backupType == DatabaseBackupType.TransactionLog && !SupportsLogBackup(metadata.RecoveryModel))
        {
            throw new DomainException(
                "log_backup_requires_full_recovery",
                $"Transaction log backup requires FULL or BULK_LOGGED recovery model, but '{metadata.DatabaseName}' uses '{metadata.RecoveryModel}'.");
        }

        if (backupType == DatabaseBackupType.Differential)
        {
            var hasFullBase = await HasFullBackupBaseAsync(lockConn, metadata.DatabaseName, cancellationToken);
            if (!hasFullBase)
            {
                throw new DomainException(
                    "missing_full_backup_base",
                    $"Cannot take a differential backup for '{metadata.DatabaseName}' because no prior Full backup exists.");
            }
        }

        var backupDir = ResolveBackupDirectory(opts.BackupDirectory, metadata.DefaultBackupPath);
        EnsureDirectoryAvailable(lockConn, backupDir);

        var useCompression = opts.UseCompression && metadata.SupportsCompression;
        var startedAt = _clock.UtcNow;
        var filePath = BuildUniqueBackupFilePath(backupDir, metadata.DatabaseName, backupType, startedAt);

        await AcquireAppLockAsync(lockConn, $"PaymentGateway_DbBackup_{metadata.DatabaseName}", cancellationToken);

        var sw = Stopwatch.StartNew();
        var record = DatabaseBackupRecord.Start(
            metadata.DatabaseName,
            backupType,
            metadata.RecoveryModel,
            filePath,
            useCompression,
            triggeredBy,
            startedAt);

        _dbContext.DatabaseBackupRecords.Add(record);
        await _dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            await ExecuteNativeBackupAsync(
                lockConn,
                metadata.DatabaseName,
                backupType,
                filePath,
                useCompression,
                timeoutSeconds,
                cancellationToken);

            var fileSize = TryGetLocalFileSize(filePath);
            BackupVerificationResultDto? verification = null;

            if (opts.VerifyAfterBackup)
            {
                verification = await VerifyBackupInternalAsync(lockConn, filePath, timeoutSeconds, cancellationToken);
                if (!verification.IsValid)
                {
                    sw.Stop();
                    record.MarkVerificationFailed(
                        verification.Message,
                        fileSize ?? verification.BackupSizeBytes,
                        _clock.UtcNow,
                        (long)sw.Elapsed.TotalMilliseconds);

                    RecordBackupAudit(record, triggeredBy, "verification_failed");
                    await _dbContext.SaveChangesAsync(cancellationToken);

                    throw new InvalidOperationException($"Backup verification failed: {verification.Message}");
                }
            }

            var lsnInfo = await ReadLatestMsdbBackupInfoAsync(lockConn, metadata.DatabaseName, cancellationToken);
            sw.Stop();

            record.MarkCompleted(
                verified: opts.VerifyAfterBackup,
                fileSizeBytes: fileSize ?? lsnInfo?.BackupSizeBytes ?? verification?.BackupSizeBytes,
                firstLsn: lsnInfo?.FirstLsn ?? verification?.FirstLsn,
                lastLsn: lsnInfo?.LastLsn ?? verification?.LastLsn,
                checkpointLsn: lsnInfo?.CheckpointLsn ?? verification?.CheckpointLsn,
                databaseBackupLsn: lsnInfo?.DatabaseBackupLsn,
                completedAtUtc: _clock.UtcNow,
                durationMs: (long)sw.Elapsed.TotalMilliseconds);

            RecordBackupAudit(record, triggeredBy, "success");
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Database {BackupType} backup completed for {DatabaseName}. File={FileName} SizeBytes={SizeBytes} Verified={Verified} DurationMs={DurationMs}",
                backupType,
                metadata.DatabaseName,
                Path.GetFileName(filePath),
                record.FileSizeBytes,
                record.IsChecksumVerified,
                record.DurationMs);

            return ToDto(record);
        }
        catch (Exception ex) when (ex is not ConflictException && ex is not DomainException)
        {
            sw.Stop();
            if (record.Status == DatabaseBackupStatus.InProgress)
            {
                var summary = DiagnosticSanitizer.SanitizeException(ex, 800) ?? "Native SQL Server backup failed.";
                record.MarkFailed(summary, _clock.UtcNow, (long)sw.Elapsed.TotalMilliseconds);
                RecordBackupAudit(record, triggeredBy, "failure");
                await _dbContext.SaveChangesAsync(CancellationToken.None);
            }

            _logger.LogError(
                ex,
                "Database {BackupType} backup failed for {DatabaseName}: {Reason}",
                backupType,
                metadata.DatabaseName,
                DiagnosticSanitizer.SanitizeException(ex, 300));

            throw;
        }
        finally
        {
            await TryReleaseAppLockAsync(lockConn, $"PaymentGateway_DbBackup_{metadata.DatabaseName}");
        }
    }

    public async Task<BackupVerificationResultDto> VerifyBackupFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new DomainException("invalid_backup_path", "Backup file path is required.");
        }

        var fullPath = Path.GetFullPath(filePath.Trim());
        var timeoutSeconds = Math.Clamp(_options.CurrentValue.BackupTimeoutSeconds, 30, 3600);

        await using var conn = new SqlConnection(RequireSqlConnectionString());
        await conn.OpenAsync(cancellationToken);

        return await VerifyBackupInternalAsync(conn, fullPath, timeoutSeconds, cancellationToken);
    }

    public async Task<IsolatedRestoreVerificationResultDto> TestRestoreToIsolatedDatabaseAsync(
        IsolatedRestoreVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.FullBackupPath))
        {
            throw new DomainException("missing_full_backup", "FullBackupPath is required for restore verification.");
        }

        var fullPath = Path.GetFullPath(request.FullBackupPath.Trim());
        var diffPath = string.IsNullOrWhiteSpace(request.DifferentialBackupPath)
            ? null
            : Path.GetFullPath(request.DifferentialBackupPath.Trim());
        var logPaths = (request.LogBackupPaths ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.GetFullPath(p.Trim()))
            .ToArray();

        var timeoutSeconds = Math.Clamp(_options.CurrentValue.BackupTimeoutSeconds, 30, 3600);
        var baseConnString = RequireSqlConnectionString();
        var builder = new SqlConnectionStringBuilder(baseConnString);
        var sourceDatabase = builder.InitialCatalog;

        string? expectedMigration;
        await using (var srcConn = new SqlConnection(baseConnString))
        {
            await srcConn.OpenAsync(cancellationToken);
            expectedMigration = await ReadLatestMigrationAsync(srcConn, sourceDatabase, cancellationToken);
        }

        builder.InitialCatalog = "master";
        var masterConnString = builder.ConnectionString;

        var tempDbName = $"PaymentGatewayDb_RestoreTest_{Guid.NewGuid():N}"[..42];
        var sw = Stopwatch.StartNew();

        await using var masterConn = new SqlConnection(masterConnString);
        await masterConn.OpenAsync(cancellationToken);

        try
        {
            var serverPaths = await ReadServerAndDatabaseMetadataAsync(masterConn, cancellationToken);
            var logicalFiles = await ReadFileListOnlyAsync(masterConn, fullPath, timeoutSeconds, cancellationToken);
            if (logicalFiles.Count == 0)
            {
                throw new InvalidOperationException("RESTORE FILELISTONLY returned no database files.");
            }

            var hasFollowUp = diffPath is not null || logPaths.Length > 0;
            var moveClauses = new List<string>(logicalFiles.Count);
            var sqlParams = new List<SqlParameter> { new("@FullPath", fullPath) };

            for (var i = 0; i < logicalFiles.Count; i++)
            {
                var file = logicalFiles[i];
                var isLog = string.Equals(file.Type, "L", StringComparison.OrdinalIgnoreCase);
                var dir = isLog ? serverPaths.DefaultLogPath : serverPaths.DefaultDataPath;
                var ext = isLog ? ".ldf" : (i == 0 ? ".mdf" : ".ndf");
                var targetFile = Path.Combine(dir, $"{tempDbName}_{i}{ext}");
                var paramName = $"@MovePath{i}";
                sqlParams.Add(new SqlParameter(paramName, targetFile));
                moveClauses.Add($"MOVE {QuoteSqlStringLiteral(file.LogicalName)} TO {paramName}");
            }

            var restoreFullSql =
                $"RESTORE DATABASE {QuoteSqlIdentifier(tempDbName)} FROM DISK = @FullPath WITH CHECKSUM, REPLACE, " +
                string.Join(", ", moveClauses) +
                (hasFollowUp ? ", NORECOVERY;" : ", RECOVERY;");

            await ExecuteNonQueryAsync(masterConn, restoreFullSql, timeoutSeconds, sqlParams, cancellationToken);

            if (diffPath is not null)
            {
                var diffFollowUp = logPaths.Length > 0;
                var restoreDiffSql =
                    $"RESTORE DATABASE {QuoteSqlIdentifier(tempDbName)} FROM DISK = @DiffPath WITH CHECKSUM" +
                    (diffFollowUp ? ", NORECOVERY;" : ", RECOVERY;");
                await ExecuteNonQueryAsync(
                    masterConn,
                    restoreDiffSql,
                    timeoutSeconds,
                    [new SqlParameter("@DiffPath", diffPath)],
                    cancellationToken);
            }

            for (var i = 0; i < logPaths.Length; i++)
            {
                var isLast = i == logPaths.Length - 1;
                var recoveryClause = isLast
                    ? (request.StopAtUtc.HasValue ? ", RECOVERY, STOPAT = @StopAt" : ", RECOVERY")
                    : ", NORECOVERY";

                var restoreLogSql =
                    $"RESTORE LOG {QuoteSqlIdentifier(tempDbName)} FROM DISK = @LogPath WITH CHECKSUM{recoveryClause};";

                var logParams = new List<SqlParameter> { new("@LogPath", logPaths[i]) };
                if (isLast && request.StopAtUtc.HasValue)
                {
                    logParams.Add(new SqlParameter("@StopAt", request.StopAtUtc.Value.UtcDateTime));
                }

                await ExecuteNonQueryAsync(masterConn, restoreLogSql, timeoutSeconds, logParams, cancellationToken);
            }

            // Run structural integrity verification on the recovered isolated database
            await ExecuteNonQueryAsync(
                masterConn,
                $"DBCC CHECKDB ({QuoteSqlIdentifier(tempDbName)}) WITH NO_INFOMSGS;",
                timeoutSeconds,
                [],
                cancellationToken);

            var restoredMigration = await ReadLatestMigrationAsync(masterConn, tempDbName, cancellationToken);
            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var table in CriticalVerificationTables)
            {
                var count = await ReadTableCountAsync(masterConn, tempDbName, table, cancellationToken);
                counts[table] = count;
            }

            sw.Stop();
            return new IsolatedRestoreVerificationResultDto(
                tempDbName,
                Succeeded: true,
                DbccCheckPassed: true,
                ExpectedMigrationId: expectedMigration,
                RestoredLatestMigrationId: restoredMigration,
                VerifiedTableCounts: counts,
                DurationMs: (long)sw.Elapsed.TotalMilliseconds,
                Message: $"Isolated restore into '{tempDbName}' passed DBCC CHECKDB and verified {counts.Count} critical tables.");
        }
        finally
        {
            // Clean up ONLY the isolated temporary restore-verification database; never touch source DBs.
            try
            {
                var dropSql =
                    $"IF DB_ID(@TempDbName) IS NOT NULL BEGIN ALTER DATABASE {QuoteSqlIdentifier(tempDbName)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {QuoteSqlIdentifier(tempDbName)}; END";
                await ExecuteNonQueryAsync(
                    masterConn,
                    dropSql,
                    timeoutSeconds: 60,
                    [new SqlParameter("@TempDbName", tempDbName)],
                    CancellationToken.None);
            }
            catch (Exception cleanupEx)
            {
                _logger.LogWarning(
                    cleanupEx,
                    "Failed to drop temporary restore verification database {TempDatabaseName}.",
                    tempDbName);
            }
        }
    }

    public async Task<BackupRetentionPruneResultDto> PruneExpiredBackupsAsync(
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        var retentionDays = Math.Max(1, opts.RetentionDays);
        var minRetainedFull = Math.Max(1, opts.MinimumRetainedFullBackups);
        var cutoff = _clock.UtcNow.AddDays(-retentionDays);

        await using var conn = new SqlConnection(RequireSqlConnectionString());
        await conn.OpenAsync(cancellationToken);

        var metadata = await ReadServerAndDatabaseMetadataAsync(conn, cancellationToken);
        var backupDir = ResolveBackupDirectory(opts.BackupDirectory, metadata.DefaultBackupPath);

        if (!Directory.Exists(backupDir))
        {
            return new BackupRetentionPruneResultDto(0, 0, 0, 0, []);
        }

        var prefixFull = $"{metadata.DatabaseName}_Full_";
        var prefixDiff = $"{metadata.DatabaseName}_Differential_";
        var prefixLog = $"{metadata.DatabaseName}_TransactionLog_";

        var allFiles = Directory.GetFiles(backupDir)
            .Select(p => new FileInfo(p))
            .Where(f =>
                f.Name.StartsWith(prefixFull, StringComparison.OrdinalIgnoreCase) ||
                f.Name.StartsWith(prefixDiff, StringComparison.OrdinalIgnoreCase) ||
                f.Name.StartsWith(prefixLog, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var fullFiles = allFiles
            .Where(f => f.Name.StartsWith(prefixFull, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ToList();

        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Always keep newest minRetainedFull full backups plus any full backup inside the retention window
        var retainedFulls = fullFiles
            .Where((f, idx) => idx < minRetainedFull || new DateTimeOffset(f.CreationTimeUtc, TimeSpan.Zero) >= cutoff)
            .ToList();

        foreach (var f in retainedFulls)
        {
            protectedPaths.Add(f.FullName);
        }

        // Preserve all differential/log backups needed for any retained full backup chain
        if (retainedFulls.Count > 0)
        {
            var earliestRetainedChainUtc = retainedFulls.Min(f => f.CreationTimeUtc).AddMinutes(-5);
            foreach (var f in allFiles.Where(f =>
                (f.Name.StartsWith(prefixDiff, StringComparison.OrdinalIgnoreCase) ||
                 f.Name.StartsWith(prefixLog, StringComparison.OrdinalIgnoreCase)) &&
                f.CreationTimeUtc >= earliestRetainedChainUtc))
            {
                protectedPaths.Add(f.FullName);
            }
        }

        var deletedPaths = new List<string>();
        long freedBytes = 0;

        foreach (var file in allFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (protectedPaths.Contains(file.FullName))
            {
                continue;
            }

            if (new DateTimeOffset(file.CreationTimeUtc, TimeSpan.Zero) >= cutoff)
            {
                continue;
            }

            var size = file.Exists ? file.Length : 0;
            file.Delete();
            freedBytes += size;
            deletedPaths.Add(file.FullName);
        }

        if (deletedPaths.Count > 0)
        {
            _logger.LogInformation(
                "Backup retention prune deleted {DeletedCount} expired backup files for {DatabaseName}, freeing {FreedBytes} bytes.",
                deletedPaths.Count,
                metadata.DatabaseName,
                freedBytes);
        }

        return new BackupRetentionPruneResultDto(
            EvaluatedFiles: allFiles.Count,
            DeletedFiles: deletedPaths.Count,
            RetainedFiles: allFiles.Count - deletedPaths.Count,
            FreedBytes: freedBytes,
            DeletedPaths: deletedPaths);
    }

    public async Task<PagedResult<DatabaseBackupRecordDto>> ListBackupHistoryAsync(
        PageRequest pageRequest,
        CancellationToken cancellationToken = default)
    {
        var pageSize = Math.Clamp(pageRequest.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(pageRequest.Cursor);

        var rows = await _dbContext.DatabaseBackupRecords
            .AsNoTracking()
            .OrderByDescending(b => b.StartedAtUtc)
            .ThenByDescending(b => b.Id)
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;
        var items = rows.Take(pageSize).Select(ToDto).ToArray();

        return new PagedResult<DatabaseBackupRecordDto>(items, pageSize, nextCursor, hasMore);
    }

    private async Task<BackupVerificationResultDto> VerifyBackupInternalAsync(
        SqlConnection conn,
        string filePath,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteNonQueryAsync(
                conn,
                "RESTORE VERIFYONLY FROM DISK = @Path WITH CHECKSUM;",
                timeoutSeconds,
                [new SqlParameter("@Path", filePath)],
                cancellationToken);

            var header = await ReadHeaderOnlyAsync(conn, filePath, timeoutSeconds, cancellationToken);
            return new BackupVerificationResultDto(
                filePath,
                IsValid: true,
                header?.BackupTypeName,
                header?.DatabaseName,
                header?.RecoveryModel,
                header?.CheckpointLsn,
                header?.FirstLsn,
                header?.LastLsn,
                header?.BackupFinishDateUtc,
                header?.BackupSizeBytes ?? TryGetLocalFileSize(filePath),
                "RESTORE VERIFYONLY WITH CHECKSUM succeeded.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BackupVerificationResultDto(
                filePath,
                IsValid: false,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                TryGetLocalFileSize(filePath),
                DiagnosticSanitizer.SanitizeException(ex, 400) ?? "Backup verification failed.");
        }
    }

    private string RequireSqlConnectionString()
    {
        var connStr = _dbContext.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            throw new InvalidOperationException("Database connection string is not configured.");
        }

        return connStr;
    }

    private string ResolveBackupDirectory(string? configuredDirectory, string instanceDefaultBackupPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory) &&
            !(configuredDirectory.Contains('<') && configuredDirectory.Contains('>')))
        {
            var trimmed = configuredDirectory.Trim();
            return Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(_environment.ContentRootPath, trimmed));
        }

        if (string.IsNullOrWhiteSpace(instanceDefaultBackupPath))
        {
            throw new InvalidOperationException(
                "DatabaseBackup:BackupDirectory is not configured and SQL Server InstanceDefaultBackupPath was empty.");
        }

        return Path.GetFullPath(instanceDefaultBackupPath.Trim());
    }

    private static void EnsureDirectoryAvailable(SqlConnection conn, string backupDirectory)
    {
        var sqlServerSeesDir = TryCheckSqlServerDirectoryExists(conn, backupDirectory);
        if (sqlServerSeesDir == true)
        {
            return;
        }

        if (!Directory.Exists(backupDirectory))
        {
            Directory.CreateDirectory(backupDirectory);
        }

        sqlServerSeesDir = TryCheckSqlServerDirectoryExists(conn, backupDirectory);
        if (sqlServerSeesDir == false)
        {
            throw new DirectoryNotFoundException(
                $"SQL Server cannot access backup directory '{backupDirectory}'. Ensure directory exists and SQL Server service has permissions.");
        }
    }

    private static bool? TryCheckSqlServerDirectoryExists(SqlConnection conn, string backupDirectory)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DECLARE @result TABLE (FileExists INT, FileIsDirectory INT, ParentDirExists INT); INSERT INTO @result EXEC master.dbo.xp_fileexist @Dir; SELECT FileIsDirectory FROM @result;";
            cmd.Parameters.Add(new SqlParameter("@Dir", backupDirectory));
            var isDir = cmd.ExecuteScalar();
            return isDir is int flag && flag == 1;
        }
        catch (SqlException)
        {
            // Under least-privilege accounts where xp_fileexist is restricted, fall back to local directory presence check.
            return null;
        }
    }

    private static string BuildUniqueBackupFilePath(
        string directory,
        string databaseName,
        DatabaseBackupType type,
        DateTimeOffset utcNow)
    {
        var safeDb = Regex.Replace(databaseName, @"[^a-zA-Z0-9_\-]", "_");
        var ext = type switch
        {
            DatabaseBackupType.Full => "bak",
            DatabaseBackupType.Differential => "dif",
            DatabaseBackupType.TransactionLog => "trn",
            _ => "bak"
        };
        var token = Guid.NewGuid().ToString("N")[..8];
        var fileName = $"{safeDb}_{type}_{utcNow:yyyyMMddTHHmmssfffZ}_{token}.{ext}";
        return Path.Combine(directory, fileName);
    }

    private static bool SupportsLogBackup(string recoveryModel) =>
        string.Equals(recoveryModel, "FULL", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(recoveryModel, "BULK_LOGGED", StringComparison.OrdinalIgnoreCase);

    private static async Task ExecuteNativeBackupAsync(
        SqlConnection conn,
        string databaseName,
        DatabaseBackupType type,
        string filePath,
        bool compress,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var withClauses = new List<string>();
        if (type == DatabaseBackupType.Differential)
        {
            withClauses.Add("DIFFERENTIAL");
        }

        withClauses.Add("CHECKSUM");
        if (compress)
        {
            withClauses.Add("COMPRESSION");
        }
        withClauses.Add("INIT");
        withClauses.Add("NAME = @BackupName");
        withClauses.Add("STATS = 10");

        var verb = type == DatabaseBackupType.TransactionLog ? "BACKUP LOG" : "BACKUP DATABASE";
        var sql = $"{verb} {QuoteSqlIdentifier(databaseName)} TO DISK = @BackupPath WITH {string.Join(", ", withClauses)};";

        await ExecuteNonQueryAsync(
            conn,
            sql,
            timeoutSeconds,
            [
                new SqlParameter("@BackupPath", filePath),
                new SqlParameter("@BackupName", $"{databaseName}-{type}-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}Z")
            ],
            cancellationToken);
    }

    private static async Task AcquireAppLockAsync(SqlConnection conn, string resourceName, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DECLARE @res INT;
            EXEC @res = sp_getapplock
                @Resource = @ResourceName,
                @LockMode = 'Exclusive',
                @LockOwner = 'Session',
                @LockTimeout = 0;
            SELECT @res;
            """;
        cmd.Parameters.Add(new SqlParameter("@ResourceName", resourceName));

        var result = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new ConflictException(
                "backup_in_progress",
                "Another database backup operation is already in progress for this database.");
        }
    }

    private static async Task TryReleaseAppLockAsync(SqlConnection conn, string resourceName)
    {
        try
        {
            if (conn.State != ConnectionState.Open) return;
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "EXEC sp_releaseapplock @Resource = @ResourceName, @LockOwner = 'Session';";
            cmd.Parameters.Add(new SqlParameter("@ResourceName", resourceName));
            await cmd.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch
        {
            // Lock releases automatically when SQL connection closes.
        }
    }

    private static async Task<bool> HasFullBackupBaseAsync(SqlConnection conn, string dbName, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CASE WHEN EXISTS (SELECT 1 FROM msdb.dbo.backupset WHERE database_name = @DbName AND type = 'D') THEN 1 ELSE 0 END;";
        cmd.Parameters.Add(new SqlParameter("@DbName", dbName));
        var scalar = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        return scalar == 1;
    }

    private static async Task<ServerDbMetadata> ReadServerAndDatabaseMetadataAsync(SqlConnection conn, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                CAST(SERVERPROPERTY('Edition') AS NVARCHAR(200)) AS Edition,
                CAST(SERVERPROPERTY('EngineEdition') AS INT) AS EngineEdition,
                CAST(SERVERPROPERTY('ProductVersion') AS NVARCHAR(100)) AS ProductVersion,
                CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS NVARCHAR(500)) AS DefaultBackupPath,
                CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(500)) AS DefaultDataPath,
                CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS NVARCHAR(500)) AS DefaultLogPath,
                d.name AS DatabaseName,
                d.recovery_model_desc AS RecoveryModel,
                d.state_desc AS DatabaseState
            FROM sys.databases d
            WHERE d.name = DB_NAME();
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("Unable to inspect SQL Server database metadata.");
        }

        var edition = reader["Edition"] as string ?? "Unknown";
        var engineEdition = Convert.ToInt32(reader["EngineEdition"], CultureInfo.InvariantCulture);
        var isExpress = edition.Contains("Express", StringComparison.OrdinalIgnoreCase);

        // EngineEdition 3 (Enterprise/Developer/Standard), 5/8 (Azure), etc. support compression unless Express.
        var supportsCompression = !isExpress && engineEdition != 4;

        return new ServerDbMetadata(
            edition,
            reader["ProductVersion"] as string ?? "Unknown",
            reader["DefaultBackupPath"] as string ?? string.Empty,
            reader["DefaultDataPath"] as string ?? string.Empty,
            reader["DefaultLogPath"] as string ?? string.Empty,
            reader["DatabaseName"] as string ?? "PaymentGatewayDb",
            reader["RecoveryModel"] as string ?? "FULL",
            reader["DatabaseState"] as string ?? "ONLINE",
            supportsCompression);
    }

    private static async Task<(decimal DataMb, decimal LogMb)> ReadDatabaseFileSizesAsync(SqlConnection conn, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                ISNULL(SUM(CASE WHEN type = 0 THEN CAST(size AS DECIMAL(18,2)) * 8.0 / 1024.0 ELSE 0 END), 0) AS DataMb,
                ISNULL(SUM(CASE WHEN type = 1 THEN CAST(size AS DECIMAL(18,2)) * 8.0 / 1024.0 ELSE 0 END), 0) AS LogMb
            FROM sys.database_files;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return (0m, 0m);
        }

        return (
            Math.Round(reader.GetDecimal(0), 2),
            Math.Round(reader.GetDecimal(1), 2));
    }

    private static async Task<MsdbBackupInfo?> ReadLatestMsdbBackupInfoAsync(SqlConnection conn, string dbName, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT TOP (1)
                CAST(first_lsn AS NVARCHAR(64)) AS FirstLsn,
                CAST(last_lsn AS NVARCHAR(64)) AS LastLsn,
                CAST(checkpoint_lsn AS NVARCHAR(64)) AS CheckpointLsn,
                CAST(database_backup_lsn AS NVARCHAR(64)) AS DatabaseBackupLsn,
                CAST(ISNULL(compressed_backup_size, backup_size) AS BIGINT) AS BackupSizeBytes
            FROM msdb.dbo.backupset
            WHERE database_name = @DbName
            ORDER BY backup_finish_date DESC, backup_set_id DESC;
            """;
        cmd.Parameters.Add(new SqlParameter("@DbName", dbName));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new MsdbBackupInfo(
            reader["FirstLsn"] as string,
            reader["LastLsn"] as string,
            reader["CheckpointLsn"] as string,
            reader["DatabaseBackupLsn"] as string,
            reader["BackupSizeBytes"] is DBNull ? null : Convert.ToInt64(reader["BackupSizeBytes"], CultureInfo.InvariantCulture));
    }

    private static async Task<BackupHeaderMetadata?> ReadHeaderOnlyAsync(SqlConnection conn, string filePath, int timeoutSeconds, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = timeoutSeconds;
        cmd.CommandText = "RESTORE HEADERONLY FROM DISK = @Path;";
        cmd.Parameters.Add(new SqlParameter("@Path", filePath));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var backupTypeCode = Convert.ToInt32(reader["BackupType"], CultureInfo.InvariantCulture);
        var backupTypeName = backupTypeCode switch
        {
            1 => "Full",
            2 => "TransactionLog",
            5 => "Differential",
            _ => $"Type_{backupTypeCode}"
        };

        DateTimeOffset? finishUtc = reader["BackupFinishDate"] is DateTime dt
            ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc))
            : null;

        long? sizeBytes = reader["CompressedBackupSize"] is not DBNull
            ? Convert.ToInt64(reader["CompressedBackupSize"], CultureInfo.InvariantCulture)
            : (reader["BackupSize"] is not DBNull
                ? Convert.ToInt64(reader["BackupSize"], CultureInfo.InvariantCulture)
                : null);

        return new BackupHeaderMetadata(
            backupTypeName,
            reader["DatabaseName"] as string,
            reader["RecoveryModel"] as string,
            reader["CheckpointLSN"]?.ToString(),
            reader["FirstLSN"]?.ToString(),
            reader["LastLSN"]?.ToString(),
            finishUtc,
            sizeBytes);
    }

    private static async Task<List<LogicalDbFile>> ReadFileListOnlyAsync(SqlConnection conn, string filePath, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var files = new List<LogicalDbFile>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = timeoutSeconds;
        cmd.CommandText = "RESTORE FILELISTONLY FROM DISK = @Path;";
        cmd.Parameters.Add(new SqlParameter("@Path", filePath));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            files.Add(new LogicalDbFile(
                reader["LogicalName"] as string ?? string.Empty,
                reader["Type"] as string ?? "D"));
        }

        return files;
    }

    private static async Task<string?> ReadLatestMigrationAsync(SqlConnection conn, string dbName, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            IF OBJECT_ID('{dbName.Replace("'", "''")}.dbo.__EFMigrationsHistory', 'U') IS NOT NULL
                SELECT TOP (1) MigrationId FROM {QuoteSqlIdentifier(dbName)}.dbo.__EFMigrationsHistory ORDER BY MigrationId DESC;
            ELSE
                SELECT NULL;
            """;
        var res = await cmd.ExecuteScalarAsync(cancellationToken);
        return res as string;
    }

    private static async Task<long> ReadTableCountAsync(SqlConnection conn, string dbName, string tableName, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT_BIG(*) FROM {QuoteSqlIdentifier(dbName)}.dbo.{QuoteSqlIdentifier(tableName)};";
        var res = await cmd.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(res, CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteNonQueryAsync(
        SqlConnection conn,
        string sql,
        int timeoutSeconds,
        IEnumerable<SqlParameter> parameters,
        CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = timeoutSeconds;
        cmd.CommandText = sql;
        foreach (var p in parameters)
        {
            cmd.Parameters.Add(p);
        }

        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private void RecordBackupAudit(DatabaseBackupRecord record, string actor, string outcome)
    {
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: $"database.backup_{record.BackupType.ToString().ToLowerInvariant()}",
            resourceType: "DatabaseBackup",
            resourceId: record.Id.ToString("D"),
            outcome: outcome,
            utcNow: _clock.UtcNow,
            correlationId: _correlationContext.CorrelationId,
            details: $"Database={record.DatabaseName};File={Path.GetFileName(record.FilePath)};Status={record.Status};SizeBytes={record.FileSizeBytes}"));
    }

    private static string QuoteSqlIdentifier(string identifier) =>
        $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string QuoteSqlStringLiteral(string literal) =>
        $"N'{literal.Replace("'", "''", StringComparison.Ordinal)}'";

    private static long? TryGetLocalFileSize(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            return info.Exists ? info.Length : null;
        }
        catch
        {
            return null;
        }
    }

    private static DatabaseBackupRecordDto ToDto(DatabaseBackupRecord r) =>
        new(
            r.Id,
            r.DatabaseName,
            r.BackupType.ToString(),
            r.RecoveryModel,
            r.Status.ToString(),
            r.FilePath,
            r.FileSizeBytes,
            r.IsCompressed,
            r.IsChecksumVerified,
            r.FirstLsn,
            r.LastLsn,
            r.CheckpointLsn,
            r.DatabaseBackupLsn,
            r.StartedAtUtc,
            r.CompletedAtUtc,
            r.DurationMs,
            r.TriggeredBy,
            r.FailureSummary);

    private static string EncodeOffsetCursor(int offset) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"off|{offset}"));

    private static int DecodeOffsetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return 0;
        try
        {
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|');
            if (parts.Length == 2 && parts[0] == "off" && int.TryParse(parts[1], out var offset) && offset >= 0)
            {
                return offset;
            }
        }
        catch
        {
        }
        return 0;
    }

    private sealed record ServerDbMetadata(
        string Edition,
        string ProductVersion,
        string DefaultBackupPath,
        string DefaultDataPath,
        string DefaultLogPath,
        string DatabaseName,
        string RecoveryModel,
        string DatabaseState,
        bool SupportsCompression);

    private sealed record MsdbBackupInfo(
        string? FirstLsn,
        string? LastLsn,
        string? CheckpointLsn,
        string? DatabaseBackupLsn,
        long? BackupSizeBytes);

    private sealed record BackupHeaderMetadata(
        string BackupTypeName,
        string? DatabaseName,
        string? RecoveryModel,
        string? CheckpointLsn,
        string? FirstLsn,
        string? LastLsn,
        DateTimeOffset? BackupFinishDateUtc,
        long? BackupSizeBytes);

    private sealed record LogicalDbFile(string LogicalName, string Type);
}

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class DatabaseBackupAndRecoveryTests : IAsyncLifetime
{
    private readonly string _databaseName = $"PaymentGatewayDb_BackupTest_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;
    private string _testBackupDir = string.Empty;
    private DbContextOptions<PaymentGatewayDbContext> _dbOptions = null!;

    public async Task InitializeAsync()
    {
        _connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _dbOptions = new DbContextOptionsBuilder<PaymentGatewayDbContext>()
            .UseSqlServer(_connectionString, sql =>
                sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName))
            .Options;

        await using var db = new PaymentGatewayDbContext(_dbOptions);
        await db.Database.MigrateAsync();

        // Ensure isolated test DB explicitly uses FULL recovery model for Full/Diff/Log chain test
        await SetRecoveryModelAsync("FULL");

        // Place test backup files in a shared local folder accessible to both the test runner (Interactive)
        // and SQL Server service (NT AUTHORITY\SERVICE) without requiring host admin elevation.
        var sharedDocs = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
        var rootPath = !string.IsNullOrWhiteSpace(sharedDocs) ? sharedDocs : Path.GetTempPath();
        _testBackupDir = Path.Combine(rootPath, $"PgDrTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testBackupDir);
    }

    private async Task SetRecoveryModelAsync(string recoveryModel)
    {
        await using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
        await conn.OpenAsync();
        var escapedDb = _databaseName.Replace("]", "]]", StringComparison.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{escapedDb}] SET RECOVERY {recoveryModel};";
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        try
        {
            await using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
            await conn.OpenAsync();
            var escapedDb = _databaseName.Replace("]", "]]", StringComparison.Ordinal);
            var escapedLiteral = _databaseName.Replace("'", "''", StringComparison.Ordinal);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"IF DB_ID(N'{escapedLiteral}') IS NOT NULL BEGIN ALTER DATABASE [{escapedDb}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{escapedDb}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            // Ignore cleanup failure during teardown
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(_testBackupDir) && Directory.Exists(_testBackupDir))
            {
                Directory.Delete(_testBackupDir, recursive: true);
            }
        }
        catch
        {
            // Ignore filesystem cleanup if locked
        }
    }

    [Fact]
    public async Task Full_Differential_TransactionLog_Verify_And_IsolatedRestore_ShouldPreserveAllDataAndIntegrity()
    {
        await using var db = new PaymentGatewayDbContext(_dbOptions);
        var service = CreateBackupService(db, new DatabaseBackupOptions
        {
            BackupDirectory = _testBackupDir,
            UseCompression = true,
            VerifyAfterBackup = true,
            RetentionDays = 7,
            MinimumRetainedFullBackups = 2
        });

        var caps = await service.GetCapabilitiesAsync();
        Assert.Equal(_databaseName, caps.DatabaseName);
        Assert.Equal("FULL", caps.RecoveryModel);
        Assert.True(caps.SupportsTransactionLogBackup);

        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");

        // Stage 1 data (before Full backup)
        var m1 = Merchant.Create("DR Merchant One", [usd], now, "mock");
        var p1 = Payment.Create(m1.Id, Money.Positive(5000, usd), "mock", now, "DR-ORD-1");
        p1.RecordAttempt(PaymentOperationType.Capture, "dr_idem_1", now);
        p1.Capture(5000, "psp_dr_1", "captured", now.AddSeconds(1));
        var r1 = p1.CreateRefund(Money.Positive(1500, usd), "dr_ref_1", now.AddSeconds(2), "Partial refund");
        r1.MarkSucceeded("psp_ref_1", "processed", now.AddSeconds(3));
        p1.ApplySucceededRefund(r1, now.AddSeconds(3));
        db.Merchants.Add(m1);
        db.Payments.Add(p1);
        await db.SaveChangesAsync();

        var fullBackup = await service.CreateBackupAsync(DatabaseBackupType.Full, "test:dr_drill");
        Assert.Equal("Full", fullBackup.BackupType);
        Assert.Equal("Verified", fullBackup.Status);
        Assert.True(fullBackup.IsChecksumVerified);
        Assert.True(fullBackup.FileSizeBytes > 0);
        Assert.False(string.IsNullOrWhiteSpace(fullBackup.FirstLsn));

        // Stage 2 data (after Full, before Differential)
        var m2 = Merchant.Create("DR Merchant Two", [usd], now.AddSeconds(10), "mock");
        var p2 = Payment.Create(m2.Id, Money.Positive(2500, usd), "mock", now.AddSeconds(10), "DR-ORD-2");
        db.Merchants.Add(m2);
        db.Payments.Add(p2);
        await db.SaveChangesAsync();

        var diffBackup = await service.CreateBackupAsync(DatabaseBackupType.Differential, "test:dr_drill");
        Assert.Equal("Differential", diffBackup.BackupType);
        Assert.Equal("Verified", diffBackup.Status);
        Assert.True(diffBackup.IsChecksumVerified);

        // Stage 3 data (after Differential, before Transaction Log)
        var m3 = Merchant.Create("DR Merchant Three", [usd], now.AddSeconds(20), "mock");
        db.Merchants.Add(m3);
        await db.SaveChangesAsync();

        var logBackup = await service.CreateBackupAsync(DatabaseBackupType.TransactionLog, "test:dr_drill");
        Assert.Equal("TransactionLog", logBackup.BackupType);
        Assert.Equal("Verified", logBackup.Status);
        Assert.True(logBackup.IsChecksumVerified);

        // Explicit RESTORE VERIFYONLY checks
        var verifyFull = await service.VerifyBackupFileAsync(fullBackup.FilePath);
        Assert.True(verifyFull.IsValid);
        Assert.Equal("Full", verifyFull.BackupType);

        var verifyDiff = await service.VerifyBackupFileAsync(diffBackup.FilePath);
        Assert.True(verifyDiff.IsValid);
        Assert.Equal("Differential", verifyDiff.BackupType);

        var verifyLog = await service.VerifyBackupFileAsync(logBackup.FilePath);
        Assert.True(verifyLog.IsValid);
        Assert.Equal("TransactionLog", verifyLog.BackupType);

        // Restore Full -> Diff -> Log into isolated temp recovery DB and verify DBCC CHECKDB + row counts
        var restoreResult = await service.TestRestoreToIsolatedDatabaseAsync(
            new IsolatedRestoreVerificationRequest(
                fullBackup.FilePath,
                diffBackup.FilePath,
                [logBackup.FilePath]));

        Assert.True(restoreResult.Succeeded);
        Assert.True(restoreResult.DbccCheckPassed);
        Assert.Equal(restoreResult.ExpectedMigrationId, restoreResult.RestoredLatestMigrationId);
        Assert.Equal(3, restoreResult.VerifiedTableCounts["Merchants"]);
        Assert.Equal(2, restoreResult.VerifiedTableCounts["Payments"]);
        Assert.Equal(1, restoreResult.VerifiedTableCounts["Refunds"]);
        // Full + Differential audit entries were committed prior to BACKUP LOG (Log audit commits after BACKUP LOG finishes)
        Assert.Equal(2, restoreResult.VerifiedTableCounts["AuditEntries"]);
        Assert.Equal(3, restoreResult.VerifiedTableCounts["DatabaseBackupRecords"]);

        // Verify temporary recovery database was dropped cleanly
        await using var masterCheck = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
        await masterCheck.OpenAsync();
        await using var checkCmd = masterCheck.CreateCommand();
        checkCmd.CommandText = "SELECT DB_ID(@Name);";
        checkCmd.Parameters.Add(new SqlParameter("@Name", restoreResult.RestoredDatabaseName));
        Assert.True(await checkCmd.ExecuteScalarAsync() is DBNull or null);

        // Backup history pagination
        var history = await service.ListBackupHistoryAsync(new Application.DTOs.PageRequest(10));
        Assert.Equal(3, history.Items.Count);
    }

    [Fact]
    public async Task TransactionLogBackup_InSimpleRecoveryModel_ShouldFailWithoutChangingRecoveryModel()
    {
        await using var db = new PaymentGatewayDbContext(_dbOptions);
        await SetRecoveryModelAsync("SIMPLE");

        var service = CreateBackupService(db, new DatabaseBackupOptions
        {
            BackupDirectory = _testBackupDir,
            VerifyAfterBackup = true
        });

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.CreateBackupAsync(DatabaseBackupType.TransactionLog, "test:simple_guard"));

        Assert.Equal("log_backup_requires_full_recovery", ex.Code);

        // Confirm recovery model was NOT altered
        var caps = await service.GetCapabilitiesAsync();
        Assert.Equal("SIMPLE", caps.RecoveryModel);
        Assert.False(caps.SupportsTransactionLogBackup);
    }

    [Fact]
    public async Task DifferentialGuard_And_ChainSafeRetentionPruning_ShouldProtectActiveRestoreChains()
    {
        await using var db = new PaymentGatewayDbContext(_dbOptions);
        var service = CreateBackupService(db, new DatabaseBackupOptions
        {
            BackupDirectory = _testBackupDir,
            UseCompression = true,
            VerifyAfterBackup = true,
            RetentionDays = 7,
            MinimumRetainedFullBackups = 2
        });

        // Differential without prior Full base must fail cleanly
        var missingBaseEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.CreateBackupAsync(DatabaseBackupType.Differential, "test:diff_guard"));
        Assert.Equal("missing_full_backup_base", missingBaseEx.Code);

        // Create 3 Full backups + 1 Differential after the latest Full
        var full1 = await service.CreateBackupAsync(DatabaseBackupType.Full, "test:retention");
        var full2 = await service.CreateBackupAsync(DatabaseBackupType.Full, "test:retention");
        var full3 = await service.CreateBackupAsync(DatabaseBackupType.Full, "test:retention");
        var diff3 = await service.CreateBackupAsync(DatabaseBackupType.Differential, "test:retention");

        // Age ONLY full1 past RetentionDays (30 days old); full2, full3, and diff3 stay inside/retained
        File.SetCreationTimeUtc(full1.FilePath, DateTime.UtcNow.AddDays(-30));
        File.SetCreationTimeUtc(full2.FilePath, DateTime.UtcNow.AddDays(-10));

        var prune = await service.PruneExpiredBackupsAsync();
        Assert.Equal(4, prune.EvaluatedFiles);
        Assert.Equal(1, prune.DeletedFiles);
        Assert.Equal(3, prune.RetainedFiles);
        Assert.False(File.Exists(full1.FilePath));
        Assert.True(File.Exists(full2.FilePath));
        Assert.True(File.Exists(full3.FilePath));
        Assert.True(File.Exists(diff3.FilePath));
    }

    private SqlServerDatabaseBackupService CreateBackupService(
        PaymentGatewayDbContext dbContext,
        DatabaseBackupOptions opts)
    {
        return new SqlServerDatabaseBackupService(
            dbContext,
            new SystemClock(),
            new CorrelationContext(),
            new TestHostEnvironment(),
            new StaticOptionsMonitor<DatabaseBackupOptions>(opts),
            NullLogger<SqlServerDatabaseBackupService>.Instance);
    }

    private sealed class SystemClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "PaymentGateway.Tests";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

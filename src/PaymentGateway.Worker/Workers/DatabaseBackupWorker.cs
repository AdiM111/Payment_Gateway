using System.Diagnostics;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Worker.Services;
using Serilog.Context;

namespace PaymentGateway.Worker.Workers;

/// <summary>
/// Optional scheduled SQL Server backup & retention worker.
/// Remains idle unless DatabaseBackup:EnableScheduledBackups is explicitly enabled in configuration.
/// </summary>
public sealed class DatabaseBackupWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<DatabaseBackupOptions> _options;
    private readonly ILogger<DatabaseBackupWorker> _logger;

    private DateTimeOffset _lastFullUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastDiffUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLogUtc = DateTimeOffset.MinValue;

    public DatabaseBackupWorker(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<DatabaseBackupOptions> options,
        ILogger<DatabaseBackupWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.CurrentValue.EnableScheduledBackups)
        {
            _logger.LogInformation(
                "Scheduled database backups are disabled (DatabaseBackup:EnableScheduledBackups=false); manual/CLI DR tools remain active.");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        _logger.LogInformation(
            "DatabaseBackupWorker started. FullInterval={FullHours}h DiffInterval={DiffHours}h LogInterval={LogMinutes}m Retention={RetentionDays}d",
            _options.CurrentValue.ScheduledFullIntervalHours,
            _options.CurrentValue.ScheduledDifferentialIntervalHours,
            _options.CurrentValue.ScheduledLogIntervalMinutes,
            _options.CurrentValue.RetentionDays);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var opts = _options.CurrentValue;
                if (!opts.EnableScheduledBackups)
                {
                    continue;
                }

                await RunScheduledCycleAsync(opts, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("DatabaseBackupWorker stopping gracefully.");
        }
    }

    private async Task RunScheduledCycleAsync(DatabaseBackupOptions opts, CancellationToken cancellationToken)
    {
        var cycleId = Guid.NewGuid().ToString("N");
        var sw = Stopwatch.StartNew();

        using var scope = _scopeFactory.CreateScope();
        scope.ServiceProvider.GetRequiredService<CorrelationContext>().SetCorrelationId(cycleId);

        using (LogContext.PushProperty("CorrelationId", cycleId))
        {
            try
            {
                var backupService = scope.ServiceProvider.GetRequiredService<IDatabaseBackupService>();
                var capabilities = await backupService.GetCapabilitiesAsync(cancellationToken);
                var now = DateTimeOffset.UtcNow;
                var executed = 0;

                if (opts.ScheduledFullIntervalHours > 0 &&
                    (now - _lastFullUtc) >= TimeSpan.FromHours(opts.ScheduledFullIntervalHours))
                {
                    await backupService.CreateBackupAsync(DatabaseBackupType.Full, "worker:scheduled_backup", cancellationToken);
                    _lastFullUtc = now;
                    _lastDiffUtc = now;
                    _lastLogUtc = now;
                    executed++;
                    await backupService.PruneExpiredBackupsAsync(cancellationToken);
                }
                else if (opts.ScheduledDifferentialIntervalHours > 0 &&
                         capabilities.LatestFullBackupAtUtc.HasValue &&
                         (now - _lastDiffUtc) >= TimeSpan.FromHours(opts.ScheduledDifferentialIntervalHours))
                {
                    await backupService.CreateBackupAsync(DatabaseBackupType.Differential, "worker:scheduled_backup", cancellationToken);
                    _lastDiffUtc = now;
                    executed++;
                }
                else if (opts.ScheduledLogIntervalMinutes > 0 &&
                         capabilities.SupportsTransactionLogBackup &&
                         capabilities.LatestFullBackupAtUtc.HasValue &&
                         (now - _lastLogUtc) >= TimeSpan.FromMinutes(opts.ScheduledLogIntervalMinutes))
                {
                    await backupService.CreateBackupAsync(DatabaseBackupType.TransactionLog, "worker:scheduled_backup", cancellationToken);
                    _lastLogUtc = now;
                    executed++;
                }

                sw.Stop();
                await WorkerExecutionHelper.TryRecordSuccessAsync(
                    scope.ServiceProvider,
                    nameof(DatabaseBackupWorker),
                    60,
                    executed,
                    _logger,
                    cancellationToken,
                    (long)sw.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _logger.LogError(ex, "DatabaseBackupWorker cycle failed.");
                await WorkerExecutionHelper.TryRecordFailureAsync(
                    scope.ServiceProvider,
                    nameof(DatabaseBackupWorker),
                    60,
                    ex,
                    _logger,
                    cancellationToken,
                    (long)sw.Elapsed.TotalMilliseconds);
            }
        }
    }
}

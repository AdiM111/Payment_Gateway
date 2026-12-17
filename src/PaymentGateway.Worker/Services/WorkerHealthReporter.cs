using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Worker.Services;

/// <summary>
/// Dependency-aware worker health reporter that verifies SQL Server connectivity and updates
/// both persistent worker heartbeats and the local container health probe marker.
/// </summary>
public interface IWorkerHealthReporter
{
    Task ReportCycleAsync(string cycleCorrelationId, int pollIntervalSeconds, CancellationToken cancellationToken);

    Task MarkUnhealthyAsync(string reason, CancellationToken cancellationToken = default);
}

public sealed class WorkerHealthReporter : IWorkerHealthReporter
{
    internal static readonly string HealthProbeFilePath =
        Path.Combine(Path.GetTempPath(), "pg-worker-health.json");

    private readonly IClock _clock;
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IWorkerHeartbeatRecorder _heartbeatRecorder;
    private readonly ILogger<WorkerHealthReporter> _logger;

    public WorkerHealthReporter(
        IClock clock,
        PaymentGatewayDbContext dbContext,
        IWorkerHeartbeatRecorder heartbeatRecorder,
        ILogger<WorkerHealthReporter> logger)
    {
        _clock = clock;
        _dbContext = dbContext;
        _heartbeatRecorder = heartbeatRecorder;
        _logger = logger;
    }

    public async Task ReportCycleAsync(
        string cycleCorrelationId,
        int pollIntervalSeconds,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sw = Stopwatch.StartNew();
        var dbConnected = await _dbContext.Database.CanConnectAsync(cancellationToken);
        if (!dbConnected)
        {
            await WriteHealthProbeAsync(healthy: false, dbConnected: false, cancellationToken);
            throw new InvalidOperationException("Worker dependency health probe failed: SQL Server database unreachable.");
        }

        sw.Stop();
        await _heartbeatRecorder.RecordSuccessAsync(
            "GatewayFoundationWorker",
            pollIntervalSeconds,
            processedCount: 1,
            durationMs: (long)sw.Elapsed.TotalMilliseconds,
            cancellationToken);

        await WriteHealthProbeAsync(healthy: true, dbConnected: true, cancellationToken);

        _logger.LogInformation(
            "Worker foundation heartbeat completed at {UtcNow}. DbConnected=true CycleCorrelationId={CorrelationId}",
            _clock.UtcNow,
            cycleCorrelationId);
    }

    public async Task MarkUnhealthyAsync(string reason, CancellationToken cancellationToken = default)
    {
        try
        {
            await WriteHealthProbeAsync(healthy: false, dbConnected: false, CancellationToken.None);
        }
        catch
        {
            // Best-effort health marker update
        }

        _logger.LogWarning("Worker marked unhealthy: {Reason}", reason);
    }

    private async Task WriteHealthProbeAsync(bool healthy, bool dbConnected, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            healthy,
            dbConnected,
            checkedAtUtc = _clock.UtcNow
        });

        var tempPath = $"{HealthProbeFilePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tempPath, payload, cancellationToken);
        File.Move(tempPath, HealthProbeFilePath, overwrite: true);
    }
}

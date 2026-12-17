using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Persists worker execution heartbeats so API observability reads real cross-process execution state.
/// </summary>
public sealed class WorkerHeartbeatRecorder : IWorkerHeartbeatRecorder
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;

    public WorkerHeartbeatRecorder(PaymentGatewayDbContext dbContext, IClock clock)
    {
        _dbContext = dbContext;
        _clock = clock;
    }

    public async Task RecordSuccessAsync(
        string workerName,
        int pollIntervalSeconds,
        int processedCount,
        long? durationMs,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var heartbeat = await GetOrCreateAsync(workerName, pollIntervalSeconds, now, cancellationToken);
        heartbeat.RecordCycleSuccess(pollIntervalSeconds, processedCount, now, durationMs);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordFailureAsync(
        string workerName,
        int pollIntervalSeconds,
        Exception exception,
        long? durationMs,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var heartbeat = await GetOrCreateAsync(workerName, pollIntervalSeconds, now, cancellationToken);
        heartbeat.RecordCycleFailure(
            pollIntervalSeconds,
            DiagnosticSanitizer.SanitizeException(exception) ?? "Worker cycle failed.",
            now,
            durationMs);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<WorkerHeartbeat> GetOrCreateAsync(
        string workerName,
        int pollIntervalSeconds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var normalized = workerName.Trim();
        var existing = await _dbContext.WorkerHeartbeats
            .FirstOrDefaultAsync(w => w.WorkerName == normalized, cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var created = WorkerHeartbeat.Initialize(normalized, pollIntervalSeconds, now);
        _dbContext.WorkerHeartbeats.Add(created);
        return created;
    }
}

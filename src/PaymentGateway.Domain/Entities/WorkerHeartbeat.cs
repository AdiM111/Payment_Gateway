using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Persisted execution heartbeat and cycle telemetry for background worker processes.
/// </summary>
public sealed class WorkerHeartbeat
{
    public string WorkerName { get; private set; } = string.Empty;

    public string Status { get; private set; } = string.Empty;

    public int PollIntervalSeconds { get; private set; }

    public DateTimeOffset? LastExecutionAtUtc { get; private set; }

    public DateTimeOffset? LastSucceededAtUtc { get; private set; }

    public DateTimeOffset? LastFailedAtUtc { get; private set; }

    public string? LastErrorSummary { get; private set; }

    public int LastBatchProcessedCount { get; private set; }

    public long TotalProcessedCount { get; private set; }

    public long TotalFailureCount { get; private set; }

    public long SuccessfulCycleCount { get; private set; }

    public int ConsecutiveFailures { get; private set; }

    public long? LastCycleDurationMs { get; private set; }

    public long TotalDurationMs { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private WorkerHeartbeat()
    {
    }

    private WorkerHeartbeat(
        string workerName,
        int pollIntervalSeconds,
        DateTimeOffset utcNow)
    {
        WorkerName = workerName;
        Status = "Starting";
        PollIntervalSeconds = Math.Max(1, pollIntervalSeconds);
        UpdatedAtUtc = utcNow;
    }

    public static WorkerHeartbeat Initialize(
        string workerName,
        int pollIntervalSeconds,
        DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(workerName))
        {
            throw new DomainException("invalid_worker_name", "WorkerName is required.");
        }

        return new WorkerHeartbeat(workerName.Trim(), pollIntervalSeconds, utcNow);
    }

    public void RecordCycleSuccess(
        int pollIntervalSeconds,
        int processedCount,
        DateTimeOffset utcNow,
        long? durationMs = null)
    {
        PollIntervalSeconds = Math.Max(1, pollIntervalSeconds);
        LastExecutionAtUtc = utcNow;
        LastSucceededAtUtc = utcNow;
        LastErrorSummary = null;
        LastBatchProcessedCount = Math.Max(0, processedCount);
        TotalProcessedCount += Math.Max(0, processedCount);
        SuccessfulCycleCount++;
        ConsecutiveFailures = 0;
        if (durationMs.HasValue && durationMs.Value >= 0)
        {
            LastCycleDurationMs = durationMs.Value;
            TotalDurationMs += durationMs.Value;
        }
        Status = "Healthy";
        UpdatedAtUtc = utcNow;
    }

    public void RecordCycleFailure(
        int pollIntervalSeconds,
        string sanitizedError,
        DateTimeOffset utcNow,
        long? durationMs = null)
    {
        PollIntervalSeconds = Math.Max(1, pollIntervalSeconds);
        LastExecutionAtUtc = utcNow;
        LastFailedAtUtc = utcNow;
        LastErrorSummary = string.IsNullOrWhiteSpace(sanitizedError)
            ? "Worker cycle failed."
            : sanitizedError.Trim()[..Math.Min(500, sanitizedError.Trim().Length)];
        LastBatchProcessedCount = 0;
        TotalFailureCount++;
        ConsecutiveFailures++;
        if (durationMs.HasValue && durationMs.Value >= 0)
        {
            LastCycleDurationMs = durationMs.Value;
            TotalDurationMs += durationMs.Value;
        }
        Status = ConsecutiveFailures >= 3 ? "Unhealthy" : "Degraded";
        UpdatedAtUtc = utcNow;
    }
}

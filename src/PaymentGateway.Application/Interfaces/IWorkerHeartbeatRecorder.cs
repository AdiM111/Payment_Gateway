namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Records real execution outcomes for background workers into persistent storage.
/// </summary>
public interface IWorkerHeartbeatRecorder
{
    Task RecordSuccessAsync(
        string workerName,
        int pollIntervalSeconds,
        int processedCount,
        CancellationToken cancellationToken = default) =>
        RecordSuccessAsync(workerName, pollIntervalSeconds, processedCount, durationMs: null, cancellationToken);

    Task RecordSuccessAsync(
        string workerName,
        int pollIntervalSeconds,
        int processedCount,
        long? durationMs,
        CancellationToken cancellationToken = default);

    Task RecordFailureAsync(
        string workerName,
        int pollIntervalSeconds,
        Exception exception,
        CancellationToken cancellationToken = default) =>
        RecordFailureAsync(workerName, pollIntervalSeconds, exception, durationMs: null, cancellationToken);

    Task RecordFailureAsync(
        string workerName,
        int pollIntervalSeconds,
        Exception exception,
        long? durationMs,
        CancellationToken cancellationToken = default);
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Worker.Services;

internal static class WorkerExecutionHelper
{
    public static async Task TryRecordSuccessAsync(
        IServiceProvider serviceProvider,
        string workerName,
        int pollIntervalSeconds,
        int processedCount,
        ILogger logger,
        CancellationToken cancellationToken,
        long? durationMs = null)
    {
        try
        {
            var recorder = serviceProvider.GetService<IWorkerHeartbeatRecorder>();
            if (recorder is not null)
            {
                await recorder.RecordSuccessAsync(
                    workerName,
                    pollIntervalSeconds,
                    processedCount,
                    durationMs,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore shutdown cancellations
        }
        catch (Exception heartbeatEx)
        {
            logger.LogDebug(heartbeatEx, "Failed to persist heartbeat success for {WorkerName}.", workerName);
        }
    }

    public static async Task TryRecordFailureAsync(
        IServiceProvider serviceProvider,
        string workerName,
        int pollIntervalSeconds,
        Exception exception,
        ILogger logger,
        CancellationToken cancellationToken,
        long? durationMs = null)
    {
        try
        {
            var recorder = serviceProvider.GetService<IWorkerHeartbeatRecorder>();
            if (recorder is not null)
            {
                await recorder.RecordFailureAsync(
                    workerName,
                    pollIntervalSeconds,
                    exception,
                    durationMs,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore shutdown cancellations
        }
        catch (Exception heartbeatEx)
        {
            logger.LogDebug(heartbeatEx, "Failed to persist heartbeat failure for {WorkerName}.", workerName);
        }
    }
}

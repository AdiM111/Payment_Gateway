using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Worker.Configurations;
using PaymentGateway.Worker.Services;
using Serilog.Context;

namespace PaymentGateway.Worker.Workers;

/// <summary>
/// Foundation background worker shell running heartbeats and bounded expired-record cleanup.
/// </summary>
public sealed class GatewayFoundationWorker : BackgroundService
{
    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WorkerOptions _options;
    private readonly ILogger<GatewayFoundationWorker> _logger;
    private DateTimeOffset _lastPruneUtc = DateTimeOffset.MinValue;

    public GatewayFoundationWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<WorkerOptions> options,
        ILogger<GatewayFoundationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalSeconds = Math.Clamp(_options.HeartbeatIntervalSeconds, 5, 300);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));

        _logger.LogInformation(
            "GatewayFoundationWorker initialized with {IntervalSeconds}s heartbeat interval.",
            intervalSeconds);

        await TryRunCycleAsync(intervalSeconds, stoppingToken);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await TryRunCycleAsync(intervalSeconds, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("GatewayFoundationWorker received cancellation signal and is stopping gracefully.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var reporter = scope.ServiceProvider.GetRequiredService<IWorkerHealthReporter>();
            await reporter.MarkUnhealthyAsync("Worker host shutting down gracefully.", cancellationToken);
        }
        catch
        {
            // Ignore shutdown cleanup errors
        }

        await base.StopAsync(cancellationToken);
    }

    private async Task TryRunCycleAsync(int intervalSeconds, CancellationToken cancellationToken)
    {
        var cycleCorrelationId = Guid.NewGuid().ToString("N");
        using var scope = _scopeFactory.CreateScope();

        var correlationContext = scope.ServiceProvider.GetRequiredService<CorrelationContext>();
        correlationContext.SetCorrelationId(cycleCorrelationId);

        using (LogContext.PushProperty("CorrelationId", cycleCorrelationId))
        {
            var reporter = scope.ServiceProvider.GetRequiredService<IWorkerHealthReporter>();
            try
            {
                await reporter.ReportCycleAsync(cycleCorrelationId, intervalSeconds, cancellationToken);

                var now = DateTimeOffset.UtcNow;
                if (now - _lastPruneUtc >= PruneInterval)
                {
                    var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyService>();
                    var deletedCount = await idempotency.PruneExpiredAsync(500, cancellationToken);
                    _lastPruneUtc = now;
                    if (deletedCount > 0)
                    {
                        _logger.LogInformation("Pruned {DeletedCount} expired idempotency records.", deletedCount);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GatewayFoundationWorker dependency health probe failed.");
                await reporter.MarkUnhealthyAsync(ex.Message, CancellationToken.None);
                await WorkerExecutionHelper.TryRecordFailureAsync(
                    scope.ServiceProvider,
                    nameof(GatewayFoundationWorker),
                    intervalSeconds,
                    ex,
                    _logger,
                    CancellationToken.None);
            }
        }
    }
}

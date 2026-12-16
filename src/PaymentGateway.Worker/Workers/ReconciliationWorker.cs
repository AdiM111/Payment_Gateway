using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Worker.Configurations;
using PaymentGateway.Worker.Services;
using Serilog.Context;

namespace PaymentGateway.Worker.Workers;

public sealed class ReconciliationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<WorkerOptions> _options;
    private readonly ILogger<ReconciliationWorker> _logger;

    public ReconciliationWorker(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<WorkerOptions> options,
        ILogger<ReconciliationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(_options.CurrentValue.ReconciliationPollIntervalSeconds, 2, 600));
        using var timer = new PeriodicTimer(interval);

        _logger.LogInformation("ReconciliationWorker started with {IntervalSeconds}s polling interval.", interval.TotalSeconds);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var cycleId = Guid.NewGuid().ToString("N");
                using var scope = _scopeFactory.CreateScope();
                scope.ServiceProvider.GetRequiredService<CorrelationContext>().SetCorrelationId(cycleId);

                using (LogContext.PushProperty("CorrelationId", cycleId))
                {
                    try
                    {
                        var processor = scope.ServiceProvider.GetRequiredService<IReconciliationProcessor>();
                        var reconciled = await processor.ReconcilePendingAsync(_options.CurrentValue.BatchSize, stoppingToken);
                        if (reconciled > 0)
                        {
                            _logger.LogInformation("ReconciliationWorker reconciled {Count} items.", reconciled);
                        }

                        await WorkerExecutionHelper.TryRecordSuccessAsync(
                            scope.ServiceProvider,
                            nameof(ReconciliationWorker),
                            (int)interval.TotalSeconds,
                            reconciled,
                            _logger,
                            stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "ReconciliationWorker cycle failed.");
                        await WorkerExecutionHelper.TryRecordFailureAsync(
                            scope.ServiceProvider,
                            nameof(ReconciliationWorker),
                            (int)interval.TotalSeconds,
                            ex,
                            _logger,
                            stoppingToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("ReconciliationWorker stopping gracefully.");
        }
    }
}

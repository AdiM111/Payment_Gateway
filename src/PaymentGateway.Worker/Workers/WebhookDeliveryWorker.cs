using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Worker.Configurations;
using PaymentGateway.Worker.Services;
using Serilog.Context;

namespace PaymentGateway.Worker.Workers;

public sealed class WebhookDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<WorkerOptions> _options;
    private readonly ILogger<WebhookDeliveryWorker> _logger;

    public WebhookDeliveryWorker(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<WorkerOptions> options,
        ILogger<WebhookDeliveryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(_options.CurrentValue.DeliveryPollIntervalSeconds, 1, 300));
        using var timer = new PeriodicTimer(interval);

        _logger.LogInformation("WebhookDeliveryWorker started with {IntervalSeconds}s polling interval.", interval.TotalSeconds);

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
                        var processor = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryProcessor>();
                        var processed = await processor.ProcessBatchAsync(_options.CurrentValue.BatchSize, stoppingToken);
                        if (processed > 0)
                        {
                            _logger.LogInformation("WebhookDeliveryWorker processed {Count} deliveries.", processed);
                        }

                        await WorkerExecutionHelper.TryRecordSuccessAsync(
                            scope.ServiceProvider,
                            nameof(WebhookDeliveryWorker),
                            (int)interval.TotalSeconds,
                            processed,
                            _logger,
                            stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "WebhookDeliveryWorker cycle failed.");
                        await WorkerExecutionHelper.TryRecordFailureAsync(
                            scope.ServiceProvider,
                            nameof(WebhookDeliveryWorker),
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
            _logger.LogInformation("WebhookDeliveryWorker stopping gracefully.");
        }
    }
}

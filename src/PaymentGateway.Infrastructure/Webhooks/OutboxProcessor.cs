using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Claims pending OutboxMessages atomically and creates per-endpoint WebhookDeliveries.
/// </summary>
public sealed class OutboxProcessor : IOutboxProcessor
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IGatewayMetrics _metrics;
    private readonly IOptionsMonitor<WebhookDeliveryOptions> _deliveryOptions;
    private readonly ILogger<OutboxProcessor> _logger;

    public OutboxProcessor(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        IGatewayMetrics metrics,
        IOptionsMonitor<WebhookDeliveryOptions> deliveryOptions,
        ILogger<OutboxProcessor> logger)
    {
        _dbContext = dbContext;
        _clock = clock;
        _metrics = metrics;
        _deliveryOptions = deliveryOptions;
        _logger = logger;
    }

    public async Task<int> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var leaseUntil = now.AddMinutes(2);
        var boundedBatch = Math.Clamp(batchSize, 1, 200);

        await UpdateBacklogMetricsAsync(now, cancellationToken);

        var claimedIds = await ClaimBatchIdsAsync(boundedBatch, now, leaseUntil, cancellationToken);
        if (claimedIds.Count == 0)
        {
            return 0;
        }

        var messages = await _dbContext.OutboxMessages
            .Where(m => claimedIds.Contains(m.Id))
            .OrderBy(m => m.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var maxAttempts = Math.Clamp(_deliveryOptions.CurrentValue.MaxAttempts, 1, 20);
        var processedCount = 0;

        foreach (var message in messages)
        {
            try
            {
                var merchantId = await ResolveMerchantIdAsync(message, cancellationToken);
                if (merchantId.HasValue)
                {
                    var endpoints = await _dbContext.MerchantWebhookEndpoints
                        .Where(e => e.MerchantId == merchantId.Value && e.Status == WebhookEndpointStatus.Active)
                        .ToListAsync(cancellationToken);

                    var matchingEndpoints = endpoints
                        .Where(e => e.MatchesEvent(message.EventType))
                        .ToList();

                    if (matchingEndpoints.Count > 0)
                    {
                        var existingEndpointIds = await _dbContext.WebhookDeliveries
                            .AsNoTracking()
                            .Where(d => d.OutboxMessageId == message.Id)
                            .Select(d => d.MerchantWebhookEndpointId)
                            .ToListAsync(cancellationToken);

                        foreach (var endpoint in matchingEndpoints)
                        {
                            if (existingEndpointIds.Contains(endpoint.Id))
                            {
                                continue;
                            }

                            _dbContext.WebhookDeliveries.Add(WebhookDelivery.Create(
                                message.Id,
                                endpoint.Id,
                                message.EventType,
                                now,
                                maxAttempts));
                        }
                    }
                }

                message.MarkProcessed(_clock.UtcNow);
                await _dbContext.SaveChangesAsync(cancellationToken);
                processedCount++;
            }
            catch (DbUpdateException ex) when (IdempotencyService.IsUniqueConstraintViolation(ex))
            {
                _dbContext.ChangeTracker.Clear();
                var reloaded = await _dbContext.OutboxMessages.FirstAsync(m => m.Id == message.Id, cancellationToken);
                reloaded.MarkProcessed(_clock.UtcNow);
                await _dbContext.SaveChangesAsync(cancellationToken);
                processedCount++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to dispatch outbox message {OutboxMessageId} ({EventType}). Scheduling retry.",
                    message.Id,
                    message.EventType);

                message.MarkFailed(ex.Message, _clock.UtcNow);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        await UpdateBacklogMetricsAsync(_clock.UtcNow, cancellationToken);
        return processedCount;
    }

    private async Task<List<Guid>> ClaimBatchIdsAsync(
        int batchSize,
        DateTimeOffset now,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE TOP ({batchSize}) OutboxMessages WITH (UPDLOCK, READPAST)
                SET Status = 'Processing',
                    LockedUntilUtc = {leaseUntil}
                OUTPUT INSERTED.Id
                WHERE (Status IN ('Pending', 'Failed') AND (NextAttemptAtUtc IS NULL OR NextAttemptAtUtc <= {now}))
                   OR (Status = 'Processing' AND LockedUntilUtc IS NOT NULL AND LockedUntilUtc < {now})
                """)
            .ToListAsync(cancellationToken);
    }

    private async Task<Guid?> ResolveMerchantIdAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (string.Equals(message.AggregateType, "Payment", StringComparison.OrdinalIgnoreCase))
        {
            return await _dbContext.Payments
                .AsNoTracking()
                .Where(p => p.Id == message.AggregateId)
                .Select(p => (Guid?)p.MerchantId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (string.Equals(message.AggregateType, "Refund", StringComparison.OrdinalIgnoreCase))
        {
            return await _dbContext.Refunds
                .AsNoTracking()
                .Where(r => r.Id == message.AggregateId)
                .Select(r => (Guid?)r.MerchantId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        try
        {
            using var doc = JsonDocument.Parse(message.Payload);
            if (doc.RootElement.TryGetProperty("merchantPublicId", out var pubProp) &&
                pubProp.GetString() is { Length: > 0 } merchantPublicId)
            {
                return await _dbContext.Merchants
                    .AsNoTracking()
                    .Where(m => m.PublicId == merchantPublicId)
                    .Select(m => (Guid?)m.Id)
                    .FirstOrDefaultAsync(cancellationToken);
            }
        }
        catch (JsonException)
        {
            // Ignore malformed payload metadata fallback.
        }

        return null;
    }

    private async Task UpdateBacklogMetricsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var pending = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Failed)
            .Select(m => m.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        if (pending.Count == 0)
        {
            _metrics.UpdateOutboxBacklog(0, 0);
            return;
        }

        var oldest = pending.Min();
        _metrics.UpdateOutboxBacklog(pending.Count, Math.Max(0, (now - oldest).TotalSeconds));
    }
}

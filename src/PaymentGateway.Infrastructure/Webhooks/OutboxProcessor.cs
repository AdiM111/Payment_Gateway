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

        var claimedIds = await ClaimBatchIdsAsync(boundedBatch, now, leaseUntil, cancellationToken);
        if (claimedIds.Count == 0)
        {
            await UpdateBacklogMetricsAsync(now, cancellationToken);
            return 0;
        }

        var messages = await _dbContext.OutboxMessages
            .Where(m => claimedIds.Contains(m.Id))
            .OrderBy(m => m.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var merchantMap = await ResolveMerchantMapAsync(messages, cancellationToken);
        var merchantIds = merchantMap.Values.Distinct().ToArray();

        var endpointsByMerchant = merchantIds.Length > 0
            ? (await _dbContext.MerchantWebhookEndpoints
                .AsNoTracking()
                .Where(e => merchantIds.Contains(e.MerchantId) && e.Status == WebhookEndpointStatus.Active)
                .ToListAsync(cancellationToken))
                .GroupBy(e => e.MerchantId)
                .ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<Guid, List<MerchantWebhookEndpoint>>();

        var existingDeliveriesLookup = (await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => claimedIds.Contains(d.OutboxMessageId))
            .Select(d => new { d.OutboxMessageId, d.MerchantWebhookEndpointId })
            .ToListAsync(cancellationToken))
            .ToLookup(x => x.OutboxMessageId, x => x.MerchantWebhookEndpointId);

        var maxAttempts = Math.Clamp(_deliveryOptions.CurrentValue.MaxAttempts, 1, 20);
        var stagedMessages = new List<OutboxMessage>(messages.Count);
        var fallbackMessages = new List<OutboxMessage>();

        foreach (var message in messages)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                if (merchantMap.TryGetValue(message.Id, out var merchantId) &&
                    endpointsByMerchant.TryGetValue(merchantId, out var endpoints))
                {
                    var existingForMessage = existingDeliveriesLookup[message.Id].ToHashSet();
                    foreach (var endpoint in endpoints)
                    {
                        if (!endpoint.MatchesEvent(message.EventType) ||
                            existingForMessage.Contains(endpoint.Id))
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

                message.MarkProcessed(now);
                stagedMessages.Add(message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to prepare outbox message {OutboxMessageId} ({EventType}). Scheduling retry.",
                    message.Id,
                    message.EventType);

                message.MarkFailed(ex.Message, _clock.UtcNow);
                fallbackMessages.Add(message);
            }
        }

        var processedCount = 0;
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            processedCount = stagedMessages.Count;
        }
        catch (DbUpdateException)
        {
            // Rare duplicate-delivery race across workers: fall back cleanly per message to preserve batch progress.
            _dbContext.ChangeTracker.Clear();
            foreach (var msg in messages)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (await ProcessSingleFallbackAsync(msg.Id, now, maxAttempts, endpointsByMerchant, merchantMap, cancellationToken))
                {
                    processedCount++;
                }
            }
        }

        await UpdateBacklogMetricsAsync(_clock.UtcNow, cancellationToken);
        return processedCount;
    }

    private async Task<bool> ProcessSingleFallbackAsync(
        Guid messageId,
        DateTimeOffset now,
        int maxAttempts,
        IReadOnlyDictionary<Guid, List<MerchantWebhookEndpoint>> endpointsByMerchant,
        IReadOnlyDictionary<Guid, Guid> merchantMap,
        CancellationToken cancellationToken)
    {
        try
        {
            var message = await _dbContext.OutboxMessages.FirstAsync(m => m.Id == messageId, cancellationToken);
            if (merchantMap.TryGetValue(message.Id, out var merchantId) &&
                endpointsByMerchant.TryGetValue(merchantId, out var endpoints))
            {
                var existingEndpointIds = await _dbContext.WebhookDeliveries
                    .AsNoTracking()
                    .Where(d => d.OutboxMessageId == message.Id)
                    .Select(d => d.MerchantWebhookEndpointId)
                    .ToListAsync(cancellationToken);

                foreach (var endpoint in endpoints)
                {
                    if (endpoint.MatchesEvent(message.EventType) && !existingEndpointIds.Contains(endpoint.Id))
                    {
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
            return true;
        }
        catch (DbUpdateException ex) when (IdempotencyService.IsUniqueConstraintViolation(ex))
        {
            _dbContext.ChangeTracker.Clear();
            var reloaded = await _dbContext.OutboxMessages.FirstAsync(m => m.Id == messageId, cancellationToken);
            reloaded.MarkProcessed(_clock.UtcNow);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            _dbContext.ChangeTracker.Clear();
            var failedMsg = await _dbContext.OutboxMessages.FirstAsync(m => m.Id == messageId, cancellationToken);
            failedMsg.MarkFailed(ex.Message, _clock.UtcNow);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return false;
        }
    }

    private async Task<Dictionary<Guid, Guid>> ResolveMerchantMapAsync(
        IReadOnlyList<OutboxMessage> messages,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, Guid>(messages.Count);

        var paymentMessages = messages
            .Where(m => string.Equals(m.AggregateType, "Payment", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (paymentMessages.Length > 0)
        {
            var payIds = paymentMessages.Select(m => m.AggregateId).Distinct().ToArray();
            var payMerchants = await _dbContext.Payments
                .AsNoTracking()
                .Where(p => payIds.Contains(p.Id))
                .Select(p => new { p.Id, p.MerchantId })
                .ToDictionaryAsync(x => x.Id, x => x.MerchantId, cancellationToken);

            foreach (var msg in paymentMessages)
            {
                if (payMerchants.TryGetValue(msg.AggregateId, out var merchantId))
                {
                    result[msg.Id] = merchantId;
                }
            }
        }

        var refundMessages = messages
            .Where(m => string.Equals(m.AggregateType, "Refund", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (refundMessages.Length > 0)
        {
            var refIds = refundMessages.Select(m => m.AggregateId).Distinct().ToArray();
            var refMerchants = await _dbContext.Refunds
                .AsNoTracking()
                .Where(r => refIds.Contains(r.Id))
                .Select(r => new { r.Id, r.MerchantId })
                .ToDictionaryAsync(x => x.Id, x => x.MerchantId, cancellationToken);

            foreach (var msg in refundMessages)
            {
                if (refMerchants.TryGetValue(msg.AggregateId, out var merchantId))
                {
                    result[msg.Id] = merchantId;
                }
            }
        }

        var otherMessages = messages.Where(m => !result.ContainsKey(m.Id) &&
            !string.Equals(m.AggregateType, "Payment", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(m.AggregateType, "Refund", StringComparison.OrdinalIgnoreCase)).ToArray();

        if (otherMessages.Length > 0)
        {
            var publicIdsByMsg = new Dictionary<Guid, string>();
            foreach (var msg in otherMessages)
            {
                try
                {
                    using var doc = JsonDocument.Parse(msg.Payload);
                    if (doc.RootElement.TryGetProperty("merchantPublicId", out var pubProp) &&
                        pubProp.GetString() is { Length: > 0 } pubId)
                    {
                        publicIdsByMsg[msg.Id] = pubId;
                    }
                }
                catch (JsonException)
                {
                }
            }

            if (publicIdsByMsg.Count > 0)
            {
                var distinctPubIds = publicIdsByMsg.Values.Distinct(StringComparer.Ordinal).ToArray();
                var merchantIds = await _dbContext.Merchants
                    .AsNoTracking()
                    .Where(m => distinctPubIds.Contains(m.PublicId))
                    .ToDictionaryAsync(m => m.PublicId, m => m.Id, cancellationToken);

                foreach (var kvp in publicIdsByMsg)
                {
                    if (merchantIds.TryGetValue(kvp.Value, out var mId))
                    {
                        result[kvp.Key] = mId;
                    }
                }
            }
        }

        return result;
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

    private async Task UpdateBacklogMetricsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var stats = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Failed)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                OldestCreatedAt = g.Min(m => (DateTimeOffset?)m.CreatedAtUtc)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (stats is null || stats.Count == 0 || !stats.OldestCreatedAt.HasValue)
        {
            _metrics.UpdateOutboxBacklog(0, 0);
            return;
        }

        _metrics.UpdateOutboxBacklog(stats.Count, Math.Max(0, (now - stats.OldestCreatedAt.Value).TotalSeconds));
    }
}

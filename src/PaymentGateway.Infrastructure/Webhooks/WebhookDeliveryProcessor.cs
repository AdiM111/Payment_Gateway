using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Claims due WebhookDeliveries atomically, signs exact payloads, sends SSRF-guarded HTTP requests
/// outside database transactions, and schedules jittered exponential retries on transient failures.
/// </summary>
public sealed class WebhookDeliveryProcessor : IWebhookDeliveryProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IWebhookSecretStore _secretStore;
    private readonly IWebhookSigner _signer;
    private readonly IWebhookHttpSender _httpSender;
    private readonly IClock _clock;
    private readonly IGatewayMetrics _metrics;
    private readonly IOptionsMonitor<WebhookDeliveryOptions> _options;
    private readonly ILogger<WebhookDeliveryProcessor> _logger;

    public WebhookDeliveryProcessor(
        PaymentGatewayDbContext dbContext,
        IWebhookSecretStore secretStore,
        IWebhookSigner signer,
        IWebhookHttpSender httpSender,
        IClock clock,
        IGatewayMetrics metrics,
        IOptionsMonitor<WebhookDeliveryOptions> options,
        ILogger<WebhookDeliveryProcessor> logger)
    {
        _dbContext = dbContext;
        _secretStore = secretStore;
        _signer = signer;
        _httpSender = httpSender;
        _clock = clock;
        _metrics = metrics;
        _options = options;
        _logger = logger;
    }

    public async Task<int> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var leaseUntil = now.AddMinutes(2);
        var boundedBatch = Math.Clamp(batchSize, 1, 100);

        var claimedIds = await ClaimDueDeliveriesAsync(boundedBatch, now, leaseUntil, cancellationToken);
        if (claimedIds.Count == 0)
        {
            return 0;
        }

        var deliveries = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => claimedIds.Contains(d.Id))
            .OrderBy(d => d.CreatedAtUtc)
            .ThenBy(d => d.Id)
            .ToListAsync(cancellationToken);

        var outboxIds = deliveries.Select(d => d.OutboxMessageId).Distinct().ToArray();
        var endpointIds = deliveries.Select(d => d.MerchantWebhookEndpointId).Distinct().ToArray();

        var outboxMap = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(o => outboxIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, cancellationToken);

        var endpointMap = await _dbContext.MerchantWebhookEndpoints
            .AsNoTracking()
            .Where(e => endpointIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, cancellationToken);

        var processed = 0;

        foreach (var snapshot in deliveries)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            outboxMap.TryGetValue(snapshot.OutboxMessageId, out var outbox);
            endpointMap.TryGetValue(snapshot.MerchantWebhookEndpointId, out var endpointSnapshot);
            await ExecuteSingleDeliveryAsync(snapshot, outbox, endpointSnapshot, cancellationToken);
            processed++;
        }

        return processed;
    }

    public async Task<bool> ProcessSingleAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var leaseUntil = now.AddMinutes(2);

        var claimed = await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE WebhookDeliveries WITH (UPDLOCK, READPAST)
                SET Status = 'Processing',
                    LockedUntilUtc = {leaseUntil}
                OUTPUT INSERTED.Id
                WHERE Id = {deliveryId}
                  AND Status IN ('Pending', 'Retrying')
                  AND (NextAttemptAtUtc IS NULL OR NextAttemptAtUtc <= {now})
                """)
            .ToListAsync(cancellationToken);

        if (claimed.Count == 0)
        {
            return false;
        }

        var snapshot = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .FirstAsync(d => d.Id == deliveryId, cancellationToken);

        var outbox = await _dbContext.OutboxMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == snapshot.OutboxMessageId, cancellationToken);

        var endpointSnapshot = await _dbContext.MerchantWebhookEndpoints
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == snapshot.MerchantWebhookEndpointId, cancellationToken);

        await ExecuteSingleDeliveryAsync(snapshot, outbox, endpointSnapshot, cancellationToken);
        return true;
    }

    private async Task ExecuteSingleDeliveryAsync(
        Domain.Entities.WebhookDelivery snapshot,
        Domain.Entities.OutboxMessage? outbox,
        Domain.Entities.MerchantWebhookEndpoint? endpointSnapshot,
        CancellationToken cancellationToken)
    {
        var opts = _options.CurrentValue;

        if (outbox is null || endpointSnapshot is null)
        {
            await MarkDeliveryPermanentFailureAsync(snapshot.Id, null, "Missing outbox message or endpoint.", cancellationToken);
            return;
        }

        if (endpointSnapshot.Status != WebhookEndpointStatus.Active)
        {
            await MarkDeliveryPermanentFailureAsync(
                snapshot.Id,
                null,
                $"Endpoint is in '{endpointSnapshot.Status}' state.",
                cancellationToken);
            return;
        }

        var sendTime = _clock.UtcNow;
        var eventId = $"evt_{outbox.Id:N}";
        byte[] bodyBytes;
        WebhookSignatureHeaders signatureHeaders;

        try
        {
            using var dataDoc = JsonDocument.Parse(outbox.Payload);
            var envelope = new MerchantWebhookEnvelope(
                "2026-12-14",
                eventId,
                outbox.EventType,
                outbox.CreatedAtUtc,
                dataDoc.RootElement.Clone());

            bodyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, JsonOptions));
            var secrets = await _secretStore.GetActiveSigningSecretsAsync(endpointSnapshot.SecretReference, cancellationToken);
            signatureHeaders = _signer.Sign(eventId, sendTime.ToUnixTimeSeconds(), bodyBytes, secrets);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to prepare signed webhook payload for delivery {DeliveryId}.",
                snapshot.Id);
            await MarkDeliveryPermanentFailureAsync(snapshot.Id, null, ex.Message, cancellationToken);
            return;
        }

        // Network I/O runs completely outside any database transaction.
        var sendResult = await _httpSender.SendAsync(
            endpointSnapshot.Url,
            bodyBytes,
            signatureHeaders,
            cancellationToken);

        var outcomeTime = _clock.UtcNow;
        var delivery = await _dbContext.WebhookDeliveries.FirstAsync(d => d.Id == snapshot.Id, cancellationToken);
        var endpoint = await _dbContext.MerchantWebhookEndpoints.FirstAsync(e => e.Id == snapshot.MerchantWebhookEndpointId, cancellationToken);

        if (sendResult.Succeeded)
        {
            delivery.MarkSucceeded(sendResult.StatusCode ?? 200, outcomeTime);
            endpoint.RecordDeliverySuccess(outcomeTime);
            _metrics.RecordWebhookDeliveryOutcome(true, "2xx");
        }
        else if (sendResult.IsTransientFailure)
        {
            var nextDelay = ComputeBackoffWithJitter(
                delivery.AttemptCount + 1,
                opts.BaseRetryDelaySeconds,
                opts.MaxRetryDelaySeconds);
            var responseClass = sendResult.StatusCode.HasValue
                ? $"{sendResult.StatusCode.Value / 100}xx"
                : "network_error";

            delivery.ScheduleRetry(
                sendResult.StatusCode,
                sendResult.ErrorSummary ?? "Transient delivery failure.",
                outcomeTime.Add(nextDelay),
                outcomeTime);

            endpoint.RecordDeliveryFailure(opts.EndpointPauseFailureThreshold, outcomeTime);

            if (delivery.Status == WebhookDeliveryStatus.DeadLettered)
            {
                _metrics.RecordWebhookDeliveryOutcome(false, responseClass);
            }
            else
            {
                _metrics.RecordWebhookDeliveryRetry(responseClass);
            }
        }
        else
        {
            var responseClass = sendResult.StatusCode.HasValue
                ? $"{sendResult.StatusCode.Value / 100}xx"
                : "client_error";
            delivery.MarkPermanentFailure(
                sendResult.StatusCode,
                sendResult.ErrorSummary ?? "Permanent delivery failure.",
                outcomeTime);
            endpoint.RecordDeliveryFailure(opts.EndpointPauseFailureThreshold, outcomeTime);
            _metrics.RecordWebhookDeliveryOutcome(false, responseClass);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task MarkDeliveryPermanentFailureAsync(
        Guid deliveryId,
        int? statusCode,
        string error,
        CancellationToken cancellationToken)
    {
        var delivery = await _dbContext.WebhookDeliveries.FirstAsync(d => d.Id == deliveryId, cancellationToken);
        delivery.MarkPermanentFailure(statusCode, error, _clock.UtcNow);
        _metrics.RecordWebhookDeliveryOutcome(false, "client_error");
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<Guid>> ClaimDueDeliveriesAsync(
        int batchSize,
        DateTimeOffset now,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE TOP ({batchSize}) WebhookDeliveries WITH (UPDLOCK, READPAST)
                SET Status = 'Processing',
                    LockedUntilUtc = {leaseUntil}
                OUTPUT INSERTED.Id
                WHERE (Status IN ('Pending', 'Retrying') AND (NextAttemptAtUtc IS NULL OR NextAttemptAtUtc <= {now}))
                   OR (Status = 'Processing' AND LockedUntilUtc IS NOT NULL AND LockedUntilUtc < {now})
                """)
            .ToListAsync(cancellationToken);
    }

    public static TimeSpan ComputeBackoffWithJitter(int attemptNumber, int baseDelaySeconds, int maxDelaySeconds)
    {
        var clampedBase = Math.Max(1, baseDelaySeconds);
        var clampedMax = Math.Max(clampedBase, maxDelaySeconds);
        var exponent = Math.Clamp(attemptNumber - 1, 0, 12);
        var rawSeconds = Math.Min(clampedMax, clampedBase * Math.Pow(2, exponent));
        var jitterFraction = RandomNumberGenerator.GetInt32(0, 250) / 1000.0; // up to +25% jitter
        return TimeSpan.FromSeconds(rawSeconds * (1.0 + jitterFraction));
    }
}

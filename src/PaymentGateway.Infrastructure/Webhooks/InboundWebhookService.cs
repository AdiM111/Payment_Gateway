using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Processes signed inbound provider webhooks with database inbox deduplication and atomic state reconciliation.
/// </summary>
public sealed class InboundWebhookService : IInboundWebhookService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IEnumerable<IProviderWebhookHandler> _handlers;
    private readonly IOutboxWriter _outboxWriter;
    private readonly IAuditRecorder _auditRecorder;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IGatewayMetrics _metrics;
    private readonly ILogger<InboundWebhookService> _logger;

    public InboundWebhookService(
        PaymentGatewayDbContext dbContext,
        IEnumerable<IProviderWebhookHandler> handlers,
        IOutboxWriter outboxWriter,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        IGatewayMetrics metrics,
        ILogger<InboundWebhookService> logger)
    {
        _dbContext = dbContext;
        _handlers = handlers;
        _outboxWriter = outboxWriter;
        _auditRecorder = auditRecorder;
        _clock = clock;
        _correlationContext = correlationContext;
        _metrics = metrics;
        _logger = logger;
    }

    public async Task<InboundWebhookAckDto> ProcessAsync(
        string provider,
        ReadOnlyMemory<byte> rawBody,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new NotFoundException("unknown_webhook_provider", "Provider identifier is required.");
        }

        var normalizedProvider = provider.Trim().ToLowerInvariant();
        var handler = _handlers.FirstOrDefault(h =>
            string.Equals(h.ProviderName, normalizedProvider, StringComparison.OrdinalIgnoreCase))
            ?? throw new NotFoundException("unknown_webhook_provider", $"Webhook provider '{normalizedProvider}' is not supported.");

        _metrics.RecordWebhookReceived(normalizedProvider);

        var now = _clock.UtcNow;
        var verification = handler.VerifyAndParse(rawBody, headers, now);
        if (!verification.Succeeded || verification.Event is null)
        {
            _metrics.RecordInvalidWebhookSignature(normalizedProvider);
            _logger.LogWarning(
                "Rejected inbound webhook from provider {Provider}: {Reason}. CorrelationId={CorrelationId}",
                normalizedProvider,
                verification.FailureReason,
                _correlationContext.CorrelationId);

            throw new UnauthorizedException(
                "invalid_webhook_signature",
                verification.FailureReason ?? "Webhook signature verification failed.");
        }

        var normalizedEvent = verification.Event;
        var rawPayloadText = Encoding.UTF8.GetString(rawBody.Span);

        var providerEvent = ProviderEvent.Receive(
            normalizedProvider,
            normalizedEvent.ProviderEventId,
            normalizedEvent.RawEventType,
            ProviderEventSignatureStatus.Valid,
            rawPayloadText,
            now);

        var strategy = _dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            _dbContext.ProviderEvents.Add(providerEvent);

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (IdempotencyService.IsUniqueConstraintViolation(ex))
            {
                _dbContext.Entry(providerEvent).State = EntityState.Detached;
                await tx.RollbackAsync(cancellationToken);

                _metrics.RecordDuplicateWebhook(normalizedProvider);
                _logger.LogInformation(
                    "Ignored duplicate provider webhook {Provider}:{EventId}. CorrelationId={CorrelationId}",
                    normalizedProvider,
                    normalizedEvent.ProviderEventId,
                    _correlationContext.CorrelationId);

                return new InboundWebhookAckDto(
                    true,
                    normalizedProvider,
                    normalizedEvent.ProviderEventId,
                    ProviderEventOutcome.IgnoredDuplicate.ToString());
            }

            await ApplyEventAsync(providerEvent, normalizedEvent, now, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);

            return new InboundWebhookAckDto(
                true,
                normalizedProvider,
                normalizedEvent.ProviderEventId,
                providerEvent.Outcome.ToString());
        });
    }

    private async Task ApplyEventAsync(
        ProviderEvent providerEvent,
        NormalizedProviderEvent normalizedEvent,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        if (normalizedEvent.NormalizedType == NormalizedWebhookEventType.Unknown)
        {
            providerEvent.MarkIgnoredDuplicate(utcNow);
            return;
        }

        if (normalizedEvent.NormalizedType is NormalizedWebhookEventType.RefundSucceeded
            or NormalizedWebhookEventType.RefundFailed
            or NormalizedWebhookEventType.RefundProcessing)
        {
            await ApplyRefundEventAsync(providerEvent, normalizedEvent, utcNow, cancellationToken);
            return;
        }

        await ApplyPaymentEventAsync(providerEvent, normalizedEvent, utcNow, cancellationToken);
    }

    private async Task ApplyPaymentEventAsync(
        ProviderEvent providerEvent,
        NormalizedProviderEvent evt,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(evt.ProviderReference))
        {
            FailEvent(providerEvent, evt.Provider, "missing_provider_reference", "Payment provider reference is missing.", utcNow);
            return;
        }

        var payment = await _dbContext.Payments
            .Include(p => p.Attempts)
            .FirstOrDefaultAsync(
                p => p.Provider == evt.Provider &&
                     (p.ProviderReference == evt.ProviderReference ||
                      (evt.ProviderOrderId != null &&
                       (p.ProviderOrderId == evt.ProviderOrderId || p.ProviderReference == evt.ProviderOrderId))),
                cancellationToken);

        if (payment is null)
        {
            FailEvent(providerEvent, evt.Provider, "unknown_provider_reference", $"No payment found for provider reference '{evt.ProviderReference}'.", utcNow);
            return;
        }

        var merchantPublicId = await _dbContext.Merchants
            .AsNoTracking()
            .Where(m => m.Id == payment.MerchantId)
            .Select(m => m.PublicId)
            .FirstAsync(cancellationToken);

        try
        {
            if (!string.IsNullOrWhiteSpace(evt.ProviderOrderId) &&
                string.IsNullOrWhiteSpace(payment.ProviderOrderId))
            {
                payment.AssignProviderOrderId(evt.ProviderOrderId);
            }

            switch (evt.NormalizedType)
            {
                case NormalizedWebhookEventType.PaymentAuthorized:
                    if (payment.Status is PaymentStatus.Authorized or PaymentStatus.Captured or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
                    {
                        providerEvent.MarkIgnoredDuplicate(utcNow);
                        return;
                    }

                    payment.Authorize(evt.ProviderReference, evt.RawEventType, utcNow);
                    break;

                case NormalizedWebhookEventType.PaymentCaptured:
                    if (payment.Status is PaymentStatus.Captured or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
                    {
                        providerEvent.MarkIgnoredDuplicate(utcNow);
                        return;
                    }

                    payment.Capture(evt.CapturedMinorUnits ?? payment.Amount.MinorUnits, evt.ProviderReference, evt.RawEventType, utcNow);
                    break;

                case NormalizedWebhookEventType.PaymentFailed:
                    if (payment.Status is PaymentStatus.Failed or PaymentStatus.Captured or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
                    {
                        providerEvent.MarkIgnoredDuplicate(utcNow);
                        return;
                    }

                    payment.Fail(evt.FailureCode, evt.FailureReason, evt.ProviderReference, evt.RawEventType, utcNow);
                    break;

                case NormalizedWebhookEventType.PaymentCancelled:
                    if (payment.Status == PaymentStatus.Cancelled)
                    {
                        providerEvent.MarkIgnoredDuplicate(utcNow);
                        return;
                    }

                    payment.Cancel(evt.RawEventType, utcNow);
                    break;
            }
        }
        catch (DomainException ex)
        {
            FailEvent(providerEvent, evt.Provider, ex.Code, ex.Message, utcNow);
            return;
        }

        providerEvent.MarkProcessed(payment.Id, utcNow);

        var outboxPayload = JsonSerializer.Serialize(new
        {
            paymentPublicId = payment.PublicId,
            merchantPublicId,
            status = payment.Status.ToString(),
            amountMinorUnits = payment.Amount.MinorUnits,
            capturedMinorUnits = payment.CapturedMinorUnits,
            currency = payment.Amount.Currency.Code,
            provider = payment.Provider,
            providerReference = payment.ProviderReference,
            source = "provider_webhook",
            providerEventId = evt.ProviderEventId,
            isSimulated = evt.IsSimulated,
            occurredAtUtc = utcNow
        }, JsonOptions);

        _outboxWriter.Enqueue(OutboxMessage.Create(
            "Payment",
            payment.Id,
            $"payment.{payment.Status.ToString().ToLowerInvariant()}",
            outboxPayload,
            utcNow,
            _correlationContext.CorrelationId));

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"provider_webhook:{evt.Provider}",
            action: $"webhook.{evt.NormalizedType.ToString().ToLowerInvariant()}",
            resourceType: "Payment",
            resourceId: payment.PublicId,
            outcome: "success",
            utcNow: utcNow,
            merchantId: payment.MerchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"ProviderEventId={evt.ProviderEventId};Status={payment.Status}"));
    }

    private async Task ApplyRefundEventAsync(
        ProviderEvent providerEvent,
        NormalizedProviderEvent evt,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(evt.ProviderReference))
        {
            FailEvent(providerEvent, evt.Provider, "missing_provider_reference", "Refund provider reference is missing.", utcNow);
            return;
        }

        var refund = await _dbContext.Refunds
            .FirstOrDefaultAsync(
                r => r.Provider == evt.Provider && r.ProviderReference == evt.ProviderReference,
                cancellationToken);

        if (refund is null)
        {
            FailEvent(providerEvent, evt.Provider, "unknown_provider_reference", $"No refund found for provider reference '{evt.ProviderReference}'.", utcNow);
            return;
        }

        var payment = await _dbContext.Payments
            .FirstAsync(p => p.Id == refund.PaymentId, cancellationToken);

        var merchantPublicId = await _dbContext.Merchants
            .AsNoTracking()
            .Where(m => m.Id == refund.MerchantId)
            .Select(m => m.PublicId)
            .FirstAsync(cancellationToken);

        try
        {
            if (evt.NormalizedType == NormalizedWebhookEventType.RefundSucceeded)
            {
                if (refund.Status == RefundStatus.Succeeded)
                {
                    providerEvent.MarkIgnoredDuplicate(utcNow);
                    return;
                }

                refund.MarkSucceeded(evt.ProviderReference, evt.RawEventType, utcNow);
                payment.ApplySucceededRefund(refund, utcNow);
            }
            else if (evt.NormalizedType == NormalizedWebhookEventType.RefundProcessing)
            {
                if (refund.Status is RefundStatus.Succeeded or RefundStatus.Failed or RefundStatus.Processing)
                {
                    providerEvent.MarkIgnoredDuplicate(utcNow);
                    return;
                }

                refund.MarkProcessing(evt.ProviderReference, evt.RawEventType, utcNow);
            }
            else if (evt.NormalizedType == NormalizedWebhookEventType.RefundFailed)
            {
                if (refund.Status == RefundStatus.Failed)
                {
                    providerEvent.MarkIgnoredDuplicate(utcNow);
                    return;
                }

                refund.MarkFailed(evt.FailureCode, evt.FailureReason, evt.ProviderReference, evt.RawEventType, utcNow);
            }
        }
        catch (DomainException ex)
        {
            FailEvent(providerEvent, evt.Provider, ex.Code, ex.Message, utcNow);
            return;
        }

        providerEvent.MarkProcessed(payment.Id, utcNow);

        var outboxPayload = JsonSerializer.Serialize(new
        {
            refundPublicId = refund.PublicId,
            paymentPublicId = payment.PublicId,
            merchantPublicId,
            status = refund.Status.ToString(),
            paymentStatus = payment.Status.ToString(),
            amountMinorUnits = refund.Amount.MinorUnits,
            currency = refund.Amount.Currency.Code,
            provider = refund.Provider,
            providerReference = refund.ProviderReference,
            source = "provider_webhook",
            providerEventId = evt.ProviderEventId,
            isSimulated = evt.IsSimulated,
            occurredAtUtc = utcNow
        }, JsonOptions);

        _outboxWriter.Enqueue(OutboxMessage.Create(
            "Refund",
            refund.Id,
            $"refund.{refund.Status.ToString().ToLowerInvariant()}",
            outboxPayload,
            utcNow,
            _correlationContext.CorrelationId));

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"provider_webhook:{evt.Provider}",
            action: $"webhook.{evt.NormalizedType.ToString().ToLowerInvariant()}",
            resourceType: "Refund",
            resourceId: refund.PublicId,
            outcome: "success",
            utcNow: utcNow,
            merchantId: refund.MerchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"ProviderEventId={evt.ProviderEventId};Status={refund.Status}"));
    }

    private void FailEvent(
        ProviderEvent providerEvent,
        string provider,
        string reasonCode,
        string message,
        DateTimeOffset utcNow)
    {
        providerEvent.MarkFailed($"{reasonCode}: {message}", utcNow);
        _metrics.RecordEventProcessingFailure(provider, reasonCode);
        _logger.LogWarning(
            "Failed to process provider event {Provider}:{EventId} ({ReasonCode}): {Message}. CorrelationId={CorrelationId}",
            provider,
            providerEvent.ProviderEventId,
            reasonCode,
            message,
            _correlationContext.CorrelationId);
    }
}

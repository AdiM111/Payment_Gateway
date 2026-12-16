using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Tracks per-endpoint outbound delivery attempts and retry schedule for an outbox event.
/// </summary>
public sealed class WebhookDelivery : BaseEntity<Guid>
{
    public Guid OutboxMessageId { get; private set; }

    public Guid MerchantWebhookEndpointId { get; private set; }

    public string EventType { get; private set; } = string.Empty;

    public WebhookDeliveryStatus Status { get; private set; }

    public int AttemptCount { get; private set; }

    public int MaxAttempts { get; private set; }

    public DateTimeOffset? NextAttemptAtUtc { get; private set; }

    public DateTimeOffset? LockedUntilUtc { get; private set; }

    public DateTimeOffset? LastAttemptAtUtc { get; private set; }

    public int? LastResponseStatusCode { get; private set; }

    public string? ResponseClass { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? DeliveredAtUtc { get; private set; }

    private WebhookDelivery()
    {
    }

    private WebhookDelivery(
        Guid id,
        Guid outboxMessageId,
        Guid merchantWebhookEndpointId,
        string eventType,
        int maxAttempts,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        OutboxMessageId = outboxMessageId;
        MerchantWebhookEndpointId = merchantWebhookEndpointId;
        EventType = eventType;
        Status = WebhookDeliveryStatus.Pending;
        AttemptCount = 0;
        MaxAttempts = maxAttempts;
        NextAttemptAtUtc = createdAtUtc;
        CreatedAtUtc = createdAtUtc;
    }

    public static WebhookDelivery Create(
        Guid outboxMessageId,
        Guid merchantWebhookEndpointId,
        string eventType,
        DateTimeOffset utcNow,
        int maxAttempts = 8)
    {
        if (outboxMessageId == Guid.Empty)
        {
            throw new DomainException("invalid_outbox_message_id", "OutboxMessageId is required.");
        }

        if (merchantWebhookEndpointId == Guid.Empty)
        {
            throw new DomainException("invalid_webhook_endpoint_id", "MerchantWebhookEndpointId is required.");
        }

        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new DomainException("invalid_event_type", "EventType is required.");
        }

        if (maxAttempts < 1)
        {
            throw new DomainException("invalid_max_attempts", "MaxAttempts must be at least 1.");
        }

        return new WebhookDelivery(
            Guid.NewGuid(),
            outboxMessageId,
            merchantWebhookEndpointId,
            eventType.Trim(),
            maxAttempts,
            utcNow);
    }

    public void MarkSucceeded(int statusCode, DateTimeOffset utcNow)
    {
        AttemptCount++;
        LastAttemptAtUtc = utcNow;
        LastResponseStatusCode = statusCode;
        ResponseClass = $"{statusCode / 100}xx";
        LastError = null;
        Status = WebhookDeliveryStatus.Succeeded;
        DeliveredAtUtc = utcNow;
        NextAttemptAtUtc = null;
        LockedUntilUtc = null;
    }

    public void MarkPermanentFailure(int? statusCode, string error, DateTimeOffset utcNow)
    {
        AttemptCount++;
        LastAttemptAtUtc = utcNow;
        LastResponseStatusCode = statusCode;
        ResponseClass = statusCode.HasValue ? $"{statusCode.Value / 100}xx" : "client_error";
        LastError = string.IsNullOrWhiteSpace(error) ? "Permanent delivery failure." : error.Trim();
        Status = WebhookDeliveryStatus.Failed;
        NextAttemptAtUtc = null;
        LockedUntilUtc = null;
    }

    public void ScheduleRetry(int? statusCode, string error, DateTimeOffset nextAttemptAtUtc, DateTimeOffset utcNow)
    {
        AttemptCount++;
        LastAttemptAtUtc = utcNow;
        LastResponseStatusCode = statusCode;
        ResponseClass = statusCode.HasValue ? $"{statusCode.Value / 100}xx" : "network_error";
        LastError = string.IsNullOrWhiteSpace(error) ? "Delivery failed." : error.Trim();
        LockedUntilUtc = null;

        if (AttemptCount >= MaxAttempts)
        {
            Status = WebhookDeliveryStatus.DeadLettered;
            NextAttemptAtUtc = null;
            return;
        }

        Status = WebhookDeliveryStatus.Retrying;
        NextAttemptAtUtc = nextAttemptAtUtc;
    }

    public void QueueManualRetry(DateTimeOffset utcNow)
    {
        if (Status == WebhookDeliveryStatus.Succeeded)
        {
            throw new DomainException("delivery_already_succeeded", "Succeeded webhook deliveries cannot be retried.");
        }

        if (Status is WebhookDeliveryStatus.Pending or WebhookDeliveryStatus.Processing)
        {
            throw new DomainException("delivery_already_queued", "Webhook delivery is already queued or currently processing.");
        }

        if (AttemptCount >= MaxAttempts)
        {
            MaxAttempts = AttemptCount + 1;
        }

        Status = WebhookDeliveryStatus.Pending;
        NextAttemptAtUtc = utcNow;
        LockedUntilUtc = null;
    }
}

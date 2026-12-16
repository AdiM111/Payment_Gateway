using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Inbox record for incoming PSP webhook events enforcing provider-level deduplication.
/// </summary>
public sealed class ProviderEvent : BaseEntity<Guid>
{
    public string Provider { get; private set; } = string.Empty;

    public string ProviderEventId { get; private set; } = string.Empty;

    public string EventType { get; private set; } = string.Empty;

    public ProviderEventSignatureStatus SignatureStatus { get; private set; }

    public ProviderEventOutcome Outcome { get; private set; }

    public Guid? PaymentId { get; private set; }

    public string RawPayload { get; private set; } = string.Empty;

    public string? FailureReason { get; private set; }

    public DateTimeOffset ReceivedAtUtc { get; private set; }

    public DateTimeOffset? ProcessedAtUtc { get; private set; }

    private ProviderEvent()
    {
    }

    private ProviderEvent(
        Guid id,
        string provider,
        string providerEventId,
        string eventType,
        ProviderEventSignatureStatus signatureStatus,
        string rawPayload,
        DateTimeOffset receivedAtUtc)
    {
        Id = id;
        Provider = provider;
        ProviderEventId = providerEventId;
        EventType = eventType;
        SignatureStatus = signatureStatus;
        Outcome = ProviderEventOutcome.Received;
        RawPayload = rawPayload;
        ReceivedAtUtc = receivedAtUtc;
    }

    public static ProviderEvent Receive(
        string provider,
        string providerEventId,
        string eventType,
        ProviderEventSignatureStatus signatureStatus,
        string rawPayload,
        DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new DomainException("invalid_provider", "Provider identifier is required.");
        }

        if (string.IsNullOrWhiteSpace(providerEventId))
        {
            throw new DomainException("invalid_provider_event_id", "ProviderEventId is required.");
        }

        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new DomainException("invalid_event_type", "EventType is required.");
        }

        return new ProviderEvent(
            Guid.NewGuid(),
            provider.Trim().ToLowerInvariant(),
            providerEventId.Trim(),
            eventType.Trim(),
            signatureStatus,
            rawPayload ?? string.Empty,
            utcNow);
    }

    public void MarkProcessed(Guid? paymentId, DateTimeOffset utcNow)
    {
        PaymentId = paymentId;
        Outcome = ProviderEventOutcome.Processed;
        ProcessedAtUtc = utcNow;
    }

    public void MarkIgnoredDuplicate(DateTimeOffset utcNow)
    {
        Outcome = ProviderEventOutcome.IgnoredDuplicate;
        ProcessedAtUtc = utcNow;
    }

    public void MarkFailed(string reason, DateTimeOffset utcNow)
    {
        Outcome = ProviderEventOutcome.Failed;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? "Event processing failed." : reason.Trim();
        ProcessedAtUtc = utcNow;
    }
}

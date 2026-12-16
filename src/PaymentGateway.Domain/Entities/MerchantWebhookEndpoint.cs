using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.Rules;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Outbound webhook destination registered by a merchant, referencing a managed signing secret.
/// </summary>
public sealed class MerchantWebhookEndpoint : AggregateRoot<Guid>
{
    private readonly List<string> _subscribedEvents = [];
    private readonly List<WebhookDelivery> _deliveries = [];

    public string PublicId { get; private set; } = string.Empty;

    public Guid MerchantId { get; private set; }

    public string Url { get; private set; } = string.Empty;

    public WebhookEndpointStatus Status { get; private set; }

    public string SecretReference { get; private set; } = string.Empty;

    public int ConsecutiveFailures { get; private set; }

    public DateTimeOffset? PausedAtUtc { get; private set; }

    public IReadOnlyCollection<string> SubscribedEvents => _subscribedEvents.AsReadOnly();

    public IReadOnlyCollection<WebhookDelivery> Deliveries => _deliveries.AsReadOnly();

    private MerchantWebhookEndpoint()
    {
    }

    private MerchantWebhookEndpoint(
        Guid id,
        string publicId,
        Guid merchantId,
        string url,
        string secretReference,
        IEnumerable<string> subscribedEvents,
        DateTimeOffset utcNow)
    {
        Id = id;
        PublicId = publicId;
        MerchantId = merchantId;
        Url = url;
        Status = WebhookEndpointStatus.Active;
        SecretReference = secretReference;
        ConsecutiveFailures = 0;
        CreatedAtUtc = utcNow;
        _subscribedEvents.AddRange(subscribedEvents
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public static MerchantWebhookEndpoint Create(
        Guid merchantId,
        string url,
        string secretReference,
        IEnumerable<string> subscribedEvents,
        DateTimeOffset utcNow)
    {
        if (merchantId == Guid.Empty)
        {
            throw new DomainException("invalid_merchant_id", "MerchantId is required.");
        }

        CheckRule(new WebhookUrlMustBeValidHttpsRule(url));

        if (string.IsNullOrWhiteSpace(secretReference))
        {
            throw new DomainException("invalid_secret_reference", "Signing secret reference is required.");
        }

        var events = subscribedEvents?.ToList() ?? [];
        if (events.Count == 0)
        {
            throw new DomainException("missing_webhook_events", "At least one subscribed event filter is required.");
        }

        return new MerchantWebhookEndpoint(
            Guid.NewGuid(),
            OpaqueId.Generate("ep"),
            merchantId,
            url.Trim(),
            secretReference.Trim(),
            events,
            utcNow);
    }

    public void RecordDeliveryFailure(int pauseThreshold, DateTimeOffset utcNow)
    {
        ConsecutiveFailures++;
        UpdatedAtUtc = utcNow;

        if (pauseThreshold > 0 && ConsecutiveFailures >= pauseThreshold)
        {
            Status = WebhookEndpointStatus.Paused;
            PausedAtUtc = utcNow;
        }
    }

    public void RecordDeliverySuccess(DateTimeOffset utcNow)
    {
        ConsecutiveFailures = 0;
        UpdatedAtUtc = utcNow;
    }

    public void Disable(DateTimeOffset utcNow)
    {
        Status = WebhookEndpointStatus.Disabled;
        UpdatedAtUtc = utcNow;
    }

    public void Activate(DateTimeOffset utcNow)
    {
        Status = WebhookEndpointStatus.Active;
        ConsecutiveFailures = 0;
        PausedAtUtc = null;
        UpdatedAtUtc = utcNow;
    }

    public void UpdateSecretReference(string newSecretReference, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(newSecretReference))
        {
            throw new DomainException("invalid_secret_reference", "Signing secret reference is required.");
        }

        SecretReference = newSecretReference.Trim();
        UpdatedAtUtc = utcNow;
    }

    public void UpdateConfiguration(
        string url,
        IEnumerable<string> subscribedEvents,
        DateTimeOffset utcNow)
    {
        CheckRule(new WebhookUrlMustBeValidHttpsRule(url));

        var events = subscribedEvents?
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        if (events.Count == 0)
        {
            throw new DomainException("missing_webhook_events", "At least one subscribed event filter is required.");
        }

        Url = url.Trim();
        _subscribedEvents.Clear();
        _subscribedEvents.AddRange(events);
        UpdatedAtUtc = utcNow;
    }

    public bool MatchesEvent(string eventType)
    {
        if (Status != WebhookEndpointStatus.Active || string.IsNullOrWhiteSpace(eventType))
        {
            return false;
        }

        return _subscribedEvents.Contains("*", StringComparer.Ordinal) ||
               _subscribedEvents.Contains(eventType.Trim(), StringComparer.OrdinalIgnoreCase);
    }
}

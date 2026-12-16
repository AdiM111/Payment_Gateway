namespace PaymentGateway.Application.DTOs;

public sealed record InboundWebhookAckDto(
    bool Received,
    string Provider,
    string EventId,
    string Outcome);

public sealed record CreateWebhookEndpointRequest(
    string Url,
    IReadOnlyCollection<string> SubscribedEvents);

public sealed record MerchantWebhookEndpointDto(
    string PublicId,
    string Url,
    string Status,
    IReadOnlyCollection<string> SubscribedEvents,
    int ConsecutiveFailures,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? PausedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>
/// Returned ONLY once when registering a webhook endpoint. Secret is never exposed again.
/// </summary>
public sealed record CreatedMerchantWebhookEndpointDto(
    MerchantWebhookEndpointDto Endpoint,
    string SigningSecret);

/// <summary>
/// Returned ONLY once when rotating a webhook endpoint signing secret.
/// </summary>
public sealed record RotatedWebhookSecretDto(
    string EndpointPublicId,
    string NewSigningSecret,
    DateTimeOffset RotatedAtUtc);

public sealed record WebhookDeliveryDto(
    Guid DeliveryId,
    string EndpointPublicId,
    string EventType,
    string Status,
    int AttemptCount,
    int MaxAttempts,
    int? LastResponseStatusCode,
    string? ResponseClass,
    string? LastError,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    DateTimeOffset? DeliveredAtUtc);

public sealed record MerchantWebhookEnvelope(
    string ApiVersion,
    string EventId,
    string EventType,
    DateTimeOffset CreatedAtUtc,
    System.Text.Json.JsonElement Data);

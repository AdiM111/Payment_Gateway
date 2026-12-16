namespace PaymentGateway.Application.DTOs;

public sealed record UpdateWebhookEndpointRequest(
    string Url,
    IReadOnlyCollection<string> SubscribedEvents);

public sealed record AdminListWebhookEndpointsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? MerchantPublicId = null,
    string? Status = null,
    string? SortDirection = null);

public sealed record AdminWebhookEndpointSummaryDto(
    string PublicId,
    string MerchantPublicId,
    string MerchantName,
    string Url,
    string Status,
    IReadOnlyCollection<string> SubscribedEvents,
    int ConsecutiveFailures,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? PausedAtUtc,
    string? LastDeliveryStatus,
    DateTimeOffset? LastDeliveryAtUtc);

public sealed record AdminListWebhookDeliveriesQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Status = null,
    string? EventType = null,
    string? MerchantPublicId = null,
    string? EndpointPublicId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortDirection = null);

public sealed record AdminWebhookDeliverySummaryDto(
    Guid DeliveryId,
    string EventId,
    string EndpointPublicId,
    string EndpointUrl,
    string MerchantPublicId,
    string MerchantName,
    string EventType,
    string Status,
    int AttemptCount,
    int MaxAttempts,
    int? LastResponseStatusCode,
    string? ResponseClass,
    string? SanitizedError,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastAttemptAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    DateTimeOffset? DeliveredAtUtc,
    bool CanRetry);

public sealed record AdminWebhookEndpointDetailsDto(
    string PublicId,
    string MerchantPublicId,
    string MerchantName,
    string MerchantStatus,
    string Url,
    string Status,
    IReadOnlyCollection<string> SubscribedEvents,
    int ConsecutiveFailures,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? PausedAtUtc,
    IReadOnlyCollection<AdminWebhookDeliverySummaryDto> RecentDeliveries);

public sealed record AdminWebhookDeliveryDetailsDto(
    Guid DeliveryId,
    string EventId,
    string EventType,
    string EndpointPublicId,
    string EndpointUrl,
    string EndpointStatus,
    string MerchantPublicId,
    string MerchantName,
    string Status,
    int AttemptCount,
    int MaxAttempts,
    int? LastResponseStatusCode,
    string? ResponseClass,
    string? SanitizedError,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastAttemptAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    DateTimeOffset? DeliveredAtUtc,
    bool CanRetry,
    IReadOnlyCollection<AdminPaymentEventDto> AuditHistory);

public sealed record RetryWebhookDeliveryResultDto(
    Guid DeliveryId,
    string EventId,
    string Status,
    int AttemptCount,
    int MaxAttempts,
    int? LastResponseStatusCode,
    string? ResponseClass,
    string? SanitizedError,
    DateTimeOffset? LastAttemptAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    DateTimeOffset? DeliveredAtUtc);

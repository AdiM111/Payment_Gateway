namespace PaymentGateway.Application.DTOs;

public sealed record CreateRefundRequest(
    long? Amount = null,
    string? Reason = null,
    string? MerchantReference = null,
    Dictionary<string, string>? Metadata = null);

public sealed record ListRefundsQuery(
    int PageSize = 25,
    string? Cursor = null);

public sealed record RefundDto(
    string PublicId,
    string PaymentPublicId,
    long Amount,
    string Currency,
    string Status,
    string Provider,
    string? ProviderReference,
    string? ProviderStatus,
    string? MerchantReference,
    string? Reason,
    IReadOnlyDictionary<string, string>? Metadata,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool IsSimulatedProvider);

public sealed record RefundOperationResult(
    int HttpStatusCode,
    RefundDto Refund,
    bool IsIdempotentReplay);

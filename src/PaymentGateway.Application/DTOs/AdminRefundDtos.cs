namespace PaymentGateway.Application.DTOs;

public sealed record AdminListRefundsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Status = null,
    string? MerchantPublicId = null,
    string? PaymentPublicId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortBy = null,
    string? SortDirection = null);

public sealed record CurrencyRefundTotalDto(
    string Currency,
    long TotalAmountMinorUnits,
    long SucceededAmountMinorUnits,
    int Count);

public sealed record AdminRefundSummaryDto(
    string PublicId,
    string PaymentPublicId,
    string MerchantPublicId,
    string MerchantName,
    long Amount,
    string Currency,
    string Status,
    string? Reason,
    string? MerchantReference,
    string Provider,
    string? ProviderReference,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool IsSimulatedProvider);

public sealed record AdminRefundPageResult(
    IReadOnlyCollection<AdminRefundSummaryDto> Items,
    int PageSize,
    string? NextCursor,
    bool HasMore,
    int TotalMatchingCount,
    IReadOnlyCollection<CurrencyRefundTotalDto> TotalsByCurrency);

public sealed record AdminRefundDetailsDto(
    string PublicId,
    string PaymentPublicId,
    string MerchantPublicId,
    string MerchantName,
    string MerchantStatus,
    long OriginalPaymentAmount,
    long PaymentCapturedAmount,
    long PaymentRefundedAmount,
    long RemainingRefundableAmount,
    string PaymentStatus,
    long Amount,
    string Currency,
    string Status,
    string? Reason,
    string? MerchantReference,
    string Provider,
    string? ProviderReference,
    string? ProviderStatus,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool IsSimulatedProvider,
    AdminIdempotencyInfoDto? Idempotency,
    IReadOnlyCollection<AdminPaymentEventDto> Events);

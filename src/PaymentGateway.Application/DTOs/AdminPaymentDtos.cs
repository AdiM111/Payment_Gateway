namespace PaymentGateway.Application.DTOs;

public sealed record AdminListPaymentsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Status = null,
    string? MerchantPublicId = null,
    string? Currency = null,
    long? MinAmountMinorUnits = null,
    long? MaxAmountMinorUnits = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortBy = null,
    string? SortDirection = null);

public sealed record AdminPaymentSummaryDto(
    string PublicId,
    string MerchantPublicId,
    string MerchantName,
    string? MerchantReference,
    long Amount,
    string Currency,
    long CapturedAmount,
    long RefundedAmount,
    string Status,
    string Provider,
    string? ProviderReference,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    bool IsSimulatedProvider);

public sealed record AdminIdempotencyInfoDto(
    string Operation,
    string Status,
    int? ResponseStatusCode,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? CompletedAtUtc);

public sealed record AdminPaymentEventDto(
    string Source,
    string EventType,
    string Outcome,
    DateTimeOffset OccurredAtUtc,
    string? ReferenceId);

public sealed record AdminPaymentDetailsDto(
    string PublicId,
    string MerchantPublicId,
    string MerchantName,
    string MerchantStatus,
    string? MerchantReference,
    long Amount,
    string Currency,
    long CapturedAmount,
    long RefundedAmount,
    string Status,
    string Provider,
    string? ProviderReference,
    string? ProviderStatus,
    string? Description,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? AuthorizedAtUtc,
    DateTimeOffset? CapturedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    DateTimeOffset? FailedAtUtc,
    bool IsSimulatedProvider,
    AdminIdempotencyInfoDto? Idempotency,
    IReadOnlyCollection<PaymentAttemptDto> Attempts,
    IReadOnlyCollection<RefundDto> Refunds,
    IReadOnlyCollection<AdminPaymentEventDto> Events);

public sealed record AdminListTransactionsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Status = null,
    string? Operation = null,
    string? MerchantPublicId = null,
    string? PaymentPublicId = null,
    long? MinAmountMinorUnits = null,
    long? MaxAmountMinorUnits = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortDirection = null);

public sealed record AdminTransactionDto(
    string TransactionReference,
    int AttemptNumber,
    string PaymentPublicId,
    string? MerchantReference,
    string MerchantPublicId,
    string MerchantName,
    string Operation,
    long Amount,
    string Currency,
    string Status,
    string Provider,
    string? ProviderReference,
    string? FailureCode,
    string? FailureMessage,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc);

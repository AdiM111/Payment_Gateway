namespace PaymentGateway.Application.DTOs;

public sealed record CreatePaymentRequest(
    long Amount,
    string Currency,
    string? MerchantReference = null,
    string? Description = null,
    string? ReturnUrl = null,
    Dictionary<string, string>? Metadata = null,
    bool CaptureImmediately = false);

public sealed record CapturePaymentRequest(long? Amount = null);

public sealed record VerifyPaymentRequest(
    string ProviderOrderId,
    string ProviderPaymentId,
    string ProviderSignature);

public sealed record CancelPaymentRequest(string? Reason = null);

public sealed record ProviderCheckoutSessionDto(
    string Provider,
    string OrderId,
    string PublishableKeyId,
    long AmountMinorUnits,
    string Currency,
    string CheckoutScriptUrl,
    string Mode);

public sealed record ListPaymentsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Status = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? MerchantReference = null);

public sealed record PaymentAttemptDto(
    string PublicId,
    int AttemptNumber,
    string Operation,
    string Status,
    string Provider,
    string? ProviderReference,
    string? FailureCode,
    string? FailureMessage,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc);

public sealed record PaymentDto(
    string PublicId,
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
    string? ReturnUrl,
    string? NextActionUrl,
    IReadOnlyDictionary<string, string>? Metadata,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? AuthorizedAtUtc,
    DateTimeOffset? CapturedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    DateTimeOffset? FailedAtUtc,
    IReadOnlyCollection<PaymentAttemptDto> Attempts,
    bool IsSimulatedProvider,
    string? ProviderOrderId = null,
    ProviderCheckoutSessionDto? Checkout = null);

public sealed record PaymentOperationResult(
    int HttpStatusCode,
    PaymentDto Payment,
    bool IsIdempotentReplay);

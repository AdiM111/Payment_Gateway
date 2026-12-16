namespace PaymentGateway.Application.Interfaces;

public enum ProviderOutcomeKind
{
    Authorized = 0,
    Captured = 1,
    RequiresAction = 2,
    Pending = 3,
    Failed = 4,
    Timeout = 5,
    Unknown = 6
}

public sealed record ProviderCreatePaymentRequest(
    string PaymentPublicId,
    long AmountMinorUnits,
    string CurrencyCode,
    string ProviderIdempotencyKey,
    string? MerchantReference,
    string? Description,
    string? ReturnUrl,
    bool CaptureImmediately,
    IReadOnlyDictionary<string, string>? Metadata);

public sealed record ProviderAuthorizePaymentRequest(
    string PaymentPublicId,
    string? ExistingProviderReference,
    long AmountMinorUnits,
    string CurrencyCode,
    string ProviderIdempotencyKey,
    string? MerchantReference);

public sealed record ProviderVerifyPaymentRequest(
    string PaymentPublicId,
    long ExpectedAmountMinorUnits,
    string ExpectedCurrencyCode,
    string? ExpectedOrderId,
    string ProvidedOrderId,
    string ProvidedPaymentId,
    string ProvidedSignature);

public sealed record ProviderCapturePaymentRequest(
    string PaymentPublicId,
    string? ProviderReference,
    long CaptureMinorUnits,
    string CurrencyCode,
    string ProviderIdempotencyKey);

public sealed record ProviderCancelPaymentRequest(
    string PaymentPublicId,
    string? ProviderReference,
    string ProviderIdempotencyKey,
    string? Reason);

public sealed record ProviderStatusRequest(
    string PaymentPublicId,
    string? ProviderReference,
    string? ProviderIdempotencyKey);

public sealed record ProviderCreateRefundRequest(
    string RefundPublicId,
    string PaymentPublicId,
    string? PaymentProviderReference,
    long AmountMinorUnits,
    string CurrencyCode,
    string ProviderIdempotencyKey,
    string? Reason,
    string? MerchantReference,
    IReadOnlyDictionary<string, string>? Metadata);

public sealed record ProviderRefundStatusRequest(
    string RefundPublicId,
    string? ProviderReference,
    string? ProviderIdempotencyKey);

public enum ProviderRefundOutcomeKind
{
    Succeeded = 0,
    Pending = 1,
    Processing = 2,
    Failed = 3,
    Timeout = 4,
    Unknown = 5
}

public sealed record ProviderRefundResult(
    string ProviderName,
    ProviderRefundOutcomeKind Outcome,
    string? ProviderReference,
    string? ProviderStatus,
    string? FailureCode,
    string? FailureReason,
    bool IsSimulated);

public sealed record ProviderOperationResult(
    string ProviderName,
    ProviderOutcomeKind Outcome,
    string? ProviderReference,
    string? ProviderStatus,
    string? NextActionUrl,
    long? CapturedMinorUnits,
    string? FailureCode,
    string? FailureReason,
    bool IsSimulated,
    string? ProviderOrderId = null);

/// <summary>
/// Builds non-secret frontend checkout initialization context for providers using client checkout SDKs.
/// </summary>
public interface IProviderCheckoutSessionBuilder
{
    DTOs.ProviderCheckoutSessionDto? BuildCheckoutSession(
        string providerName,
        string? providerOrderId,
        long amountMinorUnits,
        string currencyCode,
        string paymentStatus);
}

/// <summary>
/// Resolves configured payment provider adapters by normalized provider identifier.
/// </summary>
public interface IPaymentProviderResolver
{
    IPaymentProvider Resolve(string? providerName);
}

/// <summary>
/// Port abstracting external Payment Service Provider (PSP) payment operations.
/// </summary>
public interface IPaymentProvider
{
    string ProviderName { get; }

    bool SupportsPartialCapture { get; }

    bool SupportsMultiplePartialRefunds { get; }

    Task<ProviderOperationResult> CreatePaymentAsync(
        ProviderCreatePaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderOperationResult> AuthorizePaymentAsync(
        ProviderAuthorizePaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderOperationResult> VerifyPaymentAsync(
        ProviderVerifyPaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderOperationResult> CapturePaymentAsync(
        ProviderCapturePaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderOperationResult> CancelPaymentAsync(
        ProviderCancelPaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderOperationResult> GetPaymentStatusAsync(
        ProviderStatusRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderRefundResult> CreateRefundAsync(
        ProviderCreateRefundRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderRefundResult> GetRefundStatusAsync(
        ProviderRefundStatusRequest request,
        CancellationToken cancellationToken = default);
}

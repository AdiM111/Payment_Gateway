namespace PaymentGateway.Application.DTOs;

public interface IMerchantWriteRequest
{
    string Name { get; }
    IReadOnlyCollection<string> AllowedCurrencies { get; }
    string? DefaultProvider { get; }
    long? MaxPaymentAmountMinorUnits { get; }
    IReadOnlyCollection<string>? AllowedReturnDomains { get; }
    string? ContactPerson { get; }
    string? Email { get; }
    string? Phone { get; }
    string? BusinessAddress { get; }
    string? BusinessType { get; }
}

public sealed record CreateMerchantRequest(
    string Name,
    IReadOnlyCollection<string> AllowedCurrencies,
    string? DefaultProvider = null,
    long? MaxPaymentAmountMinorUnits = null,
    IReadOnlyCollection<string>? AllowedReturnDomains = null,
    string? ContactPerson = null,
    string? Email = null,
    string? Phone = null,
    string? BusinessAddress = null,
    string? BusinessType = null) : IMerchantWriteRequest;

public sealed record UpdateMerchantRequest(
    string Name,
    IReadOnlyCollection<string> AllowedCurrencies,
    string? DefaultProvider = null,
    long? MaxPaymentAmountMinorUnits = null,
    IReadOnlyCollection<string>? AllowedReturnDomains = null,
    string? ContactPerson = null,
    string? Email = null,
    string? Phone = null,
    string? BusinessAddress = null,
    string? BusinessType = null) : IMerchantWriteRequest;

public sealed record MerchantDto(
    string PublicId,
    string Name,
    string Status,
    IReadOnlyCollection<string> AllowedCurrencies,
    string? DefaultProvider,
    long? MaxPaymentAmountMinorUnits,
    IReadOnlyCollection<string> AllowedReturnDomains,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    string? ContactPerson = null,
    string? Email = null,
    string? Phone = null,
    string? BusinessAddress = null,
    string? BusinessType = null);

public sealed record AdminListMerchantsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Status = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortBy = null,
    string? SortDirection = null);

public sealed record AdminMerchantPaymentSummaryQuery(
    string MerchantPublicId,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null);

public sealed record AdminMerchantPaymentSummaryDto(
    string MerchantPublicId,
    string MerchantName,
    string MerchantStatus,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    int TotalPayments,
    int SuccessfulPayments,
    int FailedPayments,
    int PendingPayments,
    int CancelledPayments,
    decimal? PaymentSuccessRate,
    int TotalRefunds,
    int SucceededRefunds,
    int PendingRefunds,
    int FailedRefunds,
    int CancelledRefunds,
    DateTimeOffset? LastPaymentAtUtc,
    IReadOnlyCollection<DashboardCurrencyVolumeDto> VolumeByCurrency,
    IReadOnlyCollection<DashboardCurrencyRefundDto> RefundsByCurrency);

public sealed record AuthenticatedMerchantProfileDto(
    string MerchantPublicId,
    string Name,
    string Status,
    IReadOnlyCollection<string> AllowedCurrencies,
    string CredentialPublicId,
    IReadOnlyCollection<string> Scopes);

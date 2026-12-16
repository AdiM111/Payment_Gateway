namespace PaymentGateway.Application.DTOs;

public sealed record CreateMerchantRequest(
    string Name,
    IReadOnlyCollection<string> AllowedCurrencies,
    string? DefaultProvider = null,
    long? MaxPaymentAmountMinorUnits = null,
    IReadOnlyCollection<string>? AllowedReturnDomains = null);

public sealed record UpdateMerchantRequest(
    string Name,
    IReadOnlyCollection<string> AllowedCurrencies,
    string? DefaultProvider = null,
    long? MaxPaymentAmountMinorUnits = null,
    IReadOnlyCollection<string>? AllowedReturnDomains = null);

public sealed record MerchantDto(
    string PublicId,
    string Name,
    string Status,
    IReadOnlyCollection<string> AllowedCurrencies,
    string? DefaultProvider,
    long? MaxPaymentAmountMinorUnits,
    IReadOnlyCollection<string> AllowedReturnDomains,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

public sealed record AuthenticatedMerchantProfileDto(
    string MerchantPublicId,
    string Name,
    string Status,
    IReadOnlyCollection<string> AllowedCurrencies,
    string CredentialPublicId,
    IReadOnlyCollection<string> Scopes);

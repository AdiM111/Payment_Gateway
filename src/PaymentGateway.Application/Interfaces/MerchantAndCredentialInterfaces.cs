using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

public interface IApiKeyGenerator
{
    GeneratedApiKey Generate(bool isLive = false);

    bool TryParse(string? rawApiKey, out string keyPrefix, out string secretPart);
}

public interface IApiKeyHasher
{
    string HashSecret(string secret);

    bool VerifySecret(string secret, string storedHash);
}

public interface IMerchantContext
{
    bool IsAuthenticated { get; }

    Guid? MerchantId { get; }

    string? MerchantPublicId { get; }

    string? CredentialPublicId { get; }

    IReadOnlyCollection<string> Scopes { get; }

    bool HasScope(string scope);
}

public interface IMerchantService
{
    Task<MerchantDto> CreateAsync(CreateMerchantRequest request, string actor, CancellationToken cancellationToken = default);

    Task<PagedResult<MerchantDto>> ListAsync(AdminListMerchantsQuery query, CancellationToken cancellationToken = default);

    Task<MerchantDto> GetByPublicIdAsync(string merchantPublicId, CancellationToken cancellationToken = default);

    Task<AdminMerchantPaymentSummaryDto> GetPaymentSummaryAsync(
        AdminMerchantPaymentSummaryQuery query,
        CancellationToken cancellationToken = default);

    Task<MerchantDto> UpdateAsync(string merchantPublicId, UpdateMerchantRequest request, string actor, CancellationToken cancellationToken = default);

    Task<MerchantDto> ActivateAsync(string merchantPublicId, string actor, CancellationToken cancellationToken = default);

    Task<MerchantDto> DeactivateAsync(string merchantPublicId, string actor, CancellationToken cancellationToken = default);
}

public interface IApiCredentialService
{
    Task<CreatedApiCredentialDto> GenerateAsync(
        string merchantPublicId,
        CreateApiCredentialRequest request,
        string actor,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ApiCredentialDto>> ListByMerchantAsync(
        string merchantPublicId,
        CancellationToken cancellationToken = default);

    Task<ApiCredentialDto> RevokeAsync(
        string credentialPublicId,
        string actor,
        CancellationToken cancellationToken = default);

    Task<CreatedApiCredentialDto> RotateAsync(
        string credentialPublicId,
        RotateApiCredentialRequest request,
        string actor,
        CancellationToken cancellationToken = default);

    Task<AuthenticatedMerchantResult> AuthenticateAsync(
        string rawApiKey,
        CancellationToken cancellationToken = default);
}

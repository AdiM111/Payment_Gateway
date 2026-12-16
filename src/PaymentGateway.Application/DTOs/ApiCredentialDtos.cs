namespace PaymentGateway.Application.DTOs;

public sealed record CreateApiCredentialRequest(
    string Name,
    IReadOnlyCollection<string> Scopes,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Environment = null);

public sealed record RotateApiCredentialRequest(
    string? Name = null,
    IReadOnlyCollection<string>? Scopes = null,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Environment = null);

public sealed record ApiCredentialDto(
    string PublicId,
    string MerchantPublicId,
    string Name,
    string KeyPrefix,
    IReadOnlyCollection<string> Scopes,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

/// <summary>
/// Returned ONLY once when creating or rotating an API credential. Never persisted or re-displayed.
/// </summary>
public sealed record CreatedApiCredentialDto(
    ApiCredentialDto Credential,
    string PlaintextApiKey);

public sealed record GeneratedApiKey(
    string PlaintextApiKey,
    string KeyPrefix,
    string SecretPart);

public sealed record AuthenticatedMerchantResult(
    bool Succeeded,
    Guid? MerchantId,
    string? MerchantPublicId,
    string? CredentialPublicId,
    IReadOnlyCollection<string> Scopes,
    string? FailureReason)
{
    public static AuthenticatedMerchantResult Fail(string reason) =>
        new(false, null, null, null, [], reason);

    public static AuthenticatedMerchantResult Success(
        Guid merchantId,
        string merchantPublicId,
        string credentialPublicId,
        IReadOnlyCollection<string> scopes) =>
        new(true, merchantId, merchantPublicId, credentialPublicId, scopes, null);
}

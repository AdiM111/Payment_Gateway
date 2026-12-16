using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Merchant API authentication credential metadata storing a non-secret prefix and a one-way hash.
/// </summary>
public sealed class ApiCredential : BaseEntity<Guid>
{
    public string PublicId { get; private set; } = string.Empty;

    public Guid MerchantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string KeyPrefix { get; private set; } = string.Empty;

    public string KeyHash { get; private set; } = string.Empty;

    public string Scopes { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public DateTimeOffset? RevokedAtUtc { get; private set; }

    public DateTimeOffset? LastUsedAtUtc { get; private set; }

    private ApiCredential()
    {
    }

    private ApiCredential(
        Guid id,
        string publicId,
        Guid merchantId,
        string name,
        string keyPrefix,
        string keyHash,
        string scopes,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? expiresAtUtc)
    {
        Id = id;
        PublicId = publicId;
        MerchantId = merchantId;
        Name = name;
        KeyPrefix = keyPrefix;
        KeyHash = keyHash;
        Scopes = scopes;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public static ApiCredential Create(
        Guid merchantId,
        string name,
        string keyPrefix,
        string keyHash,
        string scopes,
        DateTimeOffset utcNow,
        DateTimeOffset? expiresAtUtc = null)
    {
        if (merchantId == Guid.Empty)
        {
            throw new DomainException("invalid_merchant_id", "MerchantId is required.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("invalid_credential_name", "Credential name is required.");
        }

        if (string.IsNullOrWhiteSpace(keyPrefix))
        {
            throw new DomainException("invalid_key_prefix", "Key prefix is required.");
        }

        if (string.IsNullOrWhiteSpace(keyHash))
        {
            throw new DomainException("invalid_key_hash", "Key hash is required.");
        }

        if (expiresAtUtc.HasValue && expiresAtUtc.Value <= utcNow)
        {
            throw new DomainException("invalid_credential_expiry", "Credential expiry must be in the future.");
        }

        return new ApiCredential(
            Guid.NewGuid(),
            OpaqueId.Generate("key"),
            merchantId,
            name.Trim(),
            keyPrefix.Trim(),
            keyHash.Trim(),
            string.IsNullOrWhiteSpace(scopes) ? "payments:read" : scopes.Trim(),
            utcNow,
            expiresAtUtc);
    }

    public bool IsActive(DateTimeOffset utcNow) =>
        RevokedAtUtc is null && (!ExpiresAtUtc.HasValue || ExpiresAtUtc.Value > utcNow);

    public void Revoke(DateTimeOffset utcNow)
    {
        if (RevokedAtUtc is not null)
        {
            return;
        }

        RevokedAtUtc = utcNow;
    }

    public void MarkUsed(DateTimeOffset utcNow) => LastUsedAtUtc = utcNow;
}

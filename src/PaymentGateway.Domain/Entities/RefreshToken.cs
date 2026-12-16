using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Persisted one-way hashed refresh token belonging to an AdminUser session family.
/// Supports rotation and reuse detection. Never stores raw refresh tokens.
/// </summary>
public sealed class RefreshToken : BaseEntity<Guid>
{
    public Guid UserId { get; private set; }

    public Guid TokenFamilyId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? RevokedAtUtc { get; private set; }

    public Guid? ReplacedByTokenId { get; private set; }

    public string? CreatedByIp { get; private set; }

    public string? RevocationReason { get; private set; }

    private RefreshToken()
    {
    }

    private RefreshToken(
        Guid id,
        Guid userId,
        Guid tokenFamilyId,
        string tokenHash,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        string? createdByIp)
    {
        Id = id;
        UserId = userId;
        TokenFamilyId = tokenFamilyId;
        TokenHash = tokenHash;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        CreatedByIp = createdByIp;
    }

    public static RefreshToken Issue(
        Guid userId,
        Guid tokenFamilyId,
        string tokenHash,
        DateTimeOffset utcNow,
        DateTimeOffset expiresAtUtc,
        string? createdByIp = null)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException("invalid_user_id", "UserId is required.");
        }

        if (tokenFamilyId == Guid.Empty)
        {
            throw new DomainException("invalid_token_family", "TokenFamilyId is required.");
        }

        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            throw new DomainException("invalid_token_hash", "TokenHash is required.");
        }

        if (expiresAtUtc <= utcNow)
        {
            throw new DomainException("invalid_token_expiry", "Refresh token expiry must be in the future.");
        }

        return new RefreshToken(
            Guid.NewGuid(),
            userId,
            tokenFamilyId,
            tokenHash.Trim(),
            utcNow,
            expiresAtUtc,
            string.IsNullOrWhiteSpace(createdByIp) ? null : createdByIp.Trim());
    }

    public bool IsExpired(DateTimeOffset utcNow) => ExpiresAtUtc <= utcNow;

    public bool IsRevoked => RevokedAtUtc.HasValue;

    public bool IsActive(DateTimeOffset utcNow) => !IsRevoked && !IsExpired(utcNow);

    public void Revoke(DateTimeOffset utcNow, string reason, Guid? replacedByTokenId = null)
    {
        if (RevokedAtUtc.HasValue)
        {
            return;
        }

        RevokedAtUtc = utcNow;
        ReplacedByTokenId = replacedByTokenId;
        RevocationReason = string.IsNullOrWhiteSpace(reason) ? "revoked" : reason.Trim();
    }
}

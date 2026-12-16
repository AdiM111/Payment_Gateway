using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Short-lived, single-use, one-way hashed password reset token for AdminUser recovery.
/// Never stores raw reset tokens.
/// </summary>
public sealed class PasswordResetToken : BaseEntity<Guid>
{
    public Guid UserId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? UsedAtUtc { get; private set; }

    private PasswordResetToken()
    {
    }

    private PasswordResetToken(
        Guid id,
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        Id = id;
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public static PasswordResetToken Create(
        Guid userId,
        string tokenHash,
        DateTimeOffset utcNow,
        DateTimeOffset expiresAtUtc)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException("invalid_user_id", "UserId is required.");
        }

        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            throw new DomainException("invalid_token_hash", "TokenHash is required.");
        }

        if (expiresAtUtc <= utcNow)
        {
            throw new DomainException("invalid_token_expiry", "Password reset token expiry must be in the future.");
        }

        return new PasswordResetToken(Guid.NewGuid(), userId, tokenHash.Trim(), utcNow, expiresAtUtc);
    }

    public bool IsUsable(DateTimeOffset utcNow) => !UsedAtUtc.HasValue && ExpiresAtUtc > utcNow;

    public void MarkUsed(DateTimeOffset utcNow)
    {
        if (UsedAtUtc.HasValue)
        {
            return;
        }

        UsedAtUtc = utcNow;
    }
}

using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Short-lived, single-use, hashed MFA challenge issued after password verification for MFA-enabled accounts.
/// </summary>
public sealed class MfaChallenge : BaseEntity<Guid>
{
    public Guid UserId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? ConsumedAtUtc { get; private set; }

    public int FailedAttemptCount { get; private set; }

    public string? ClientIp { get; private set; }

    private MfaChallenge()
    {
    }

    private MfaChallenge(
        Guid id,
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        string? clientIp)
    {
        Id = id;
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        ClientIp = string.IsNullOrWhiteSpace(clientIp) ? null : clientIp.Trim();
    }

    public static MfaChallenge Create(
        Guid userId,
        string tokenHash,
        DateTimeOffset utcNow,
        DateTimeOffset expiresAtUtc,
        string? clientIp)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException("invalid_user_id", "UserId is required.");
        }

        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            throw new DomainException("invalid_challenge_hash", "Challenge token hash is required.");
        }

        if (expiresAtUtc <= utcNow)
        {
            throw new DomainException("invalid_challenge_expiry", "MFA challenge expiry must be in the future.");
        }

        return new MfaChallenge(Guid.NewGuid(), userId, tokenHash.Trim(), utcNow, expiresAtUtc, clientIp);
    }

    public bool IsUsable(DateTimeOffset utcNow, int maxAttempts = 5) =>
        !ConsumedAtUtc.HasValue &&
        ExpiresAtUtc > utcNow &&
        FailedAttemptCount < Math.Max(1, maxAttempts);

    public void RecordFailedAttempt(DateTimeOffset utcNow, int maxAttempts = 5)
    {
        FailedAttemptCount++;
        if (FailedAttemptCount >= Math.Max(1, maxAttempts))
        {
            ConsumedAtUtc ??= utcNow;
        }
    }

    public void MarkConsumed(DateTimeOffset utcNow)
    {
        ConsumedAtUtc ??= utcNow;
    }
}

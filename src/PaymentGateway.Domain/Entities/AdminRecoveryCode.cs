using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Hashed single-use backup recovery code for AdminUser MFA recovery.
/// Raw recovery codes are returned once at creation and never persisted.
/// </summary>
public sealed class AdminRecoveryCode : BaseEntity<Guid>
{
    public Guid UserId { get; private set; }

    public string CodeHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? UsedAtUtc { get; private set; }

    public bool IsActive => !UsedAtUtc.HasValue;

    private AdminRecoveryCode()
    {
    }

    private AdminRecoveryCode(Guid id, Guid userId, string codeHash, DateTimeOffset createdAtUtc)
    {
        Id = id;
        UserId = userId;
        CodeHash = codeHash;
        CreatedAtUtc = createdAtUtc;
    }

    public static AdminRecoveryCode Create(Guid userId, string codeHash, DateTimeOffset utcNow)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException("invalid_user_id", "UserId is required.");
        }

        if (string.IsNullOrWhiteSpace(codeHash))
        {
            throw new DomainException("invalid_recovery_code_hash", "Recovery code hash is required.");
        }

        return new AdminRecoveryCode(Guid.NewGuid(), userId, codeHash.Trim(), utcNow);
    }

    public void MarkUsed(DateTimeOffset utcNow)
    {
        UsedAtUtc ??= utcNow;
    }
}

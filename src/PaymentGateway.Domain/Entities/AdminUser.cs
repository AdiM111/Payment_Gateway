using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Privileged administrative operator account authenticated via email, salted password hash, and JWT/refresh tokens.
/// </summary>
public sealed class AdminUser : BaseEntity<Guid>
{
    public string FullName { get; private set; } = string.Empty;

    public string Email { get; private set; } = string.Empty;

    public string NormalizedEmail { get; private set; } = string.Empty;

    public string PasswordHash { get; private set; } = string.Empty;

    public string PasswordSalt { get; private set; } = string.Empty;

    public AdminRole Role { get; private set; }

    public bool IsActive { get; private set; }

    public bool MustChangePassword { get; private set; }

    public int FailedLoginCount { get; private set; }

    public DateTimeOffset? LockoutEndUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public DateTimeOffset? LastLoginAtUtc { get; private set; }

    public bool MfaEnabled { get; private set; }

    public string? EncryptedMfaSecret { get; private set; }

    public string? PendingEncryptedMfaSecret { get; private set; }

    public DateTimeOffset? PendingMfaExpiresAtUtc { get; private set; }

    public long? LastUsedTotpTimeStep { get; private set; }

    public DateTimeOffset? MfaEnabledAtUtc { get; private set; }

    private AdminUser()
    {
    }

    private AdminUser(
        Guid id,
        string fullName,
        string email,
        string normalizedEmail,
        string passwordHash,
        string passwordSalt,
        AdminRole role,
        bool mustChangePassword,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        FullName = fullName;
        Email = email;
        NormalizedEmail = normalizedEmail;
        PasswordHash = passwordHash;
        PasswordSalt = passwordSalt;
        Role = role;
        IsActive = true;
        MustChangePassword = mustChangePassword;
        FailedLoginCount = 0;
        CreatedAtUtc = createdAtUtc;
    }

    public static AdminUser Create(
        string fullName,
        string email,
        string passwordHash,
        string passwordSalt,
        AdminRole role,
        DateTimeOffset utcNow,
        bool mustChangePassword = false)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw new DomainException("invalid_full_name", "Full name is required.");
        }

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            throw new DomainException("invalid_email", "A valid email address is required.");
        }

        if (string.IsNullOrWhiteSpace(passwordHash) || string.IsNullOrWhiteSpace(passwordSalt))
        {
            throw new DomainException("invalid_password_hash", "Password hash and salt are required.");
        }

        var trimmedEmail = email.Trim();
        return new AdminUser(
            Guid.NewGuid(),
            fullName.Trim(),
            trimmedEmail,
            trimmedEmail.ToUpperInvariant(),
            passwordHash.Trim(),
            passwordSalt.Trim(),
            role,
            mustChangePassword,
            utcNow);
    }

    public bool IsLockedOut(DateTimeOffset utcNow) =>
        LockoutEndUtc.HasValue && LockoutEndUtc.Value > utcNow;

    public void RecordSuccessfulLogin(DateTimeOffset utcNow)
    {
        FailedLoginCount = 0;
        LockoutEndUtc = null;
        LastLoginAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    public void RecordFailedLogin(int maxFailedAttempts, TimeSpan lockoutDuration, DateTimeOffset utcNow)
    {
        FailedLoginCount++;
        UpdatedAtUtc = utcNow;

        if (FailedLoginCount >= Math.Max(3, maxFailedAttempts))
        {
            LockoutEndUtc = utcNow.Add(lockoutDuration);
        }
    }

    public void UpdatePassword(string passwordHash, string passwordSalt, DateTimeOffset utcNow, bool clearMustChange = true)
    {
        if (string.IsNullOrWhiteSpace(passwordHash) || string.IsNullOrWhiteSpace(passwordSalt))
        {
            throw new DomainException("invalid_password_hash", "Password hash and salt are required.");
        }

        PasswordHash = passwordHash.Trim();
        PasswordSalt = passwordSalt.Trim();
        FailedLoginCount = 0;
        LockoutEndUtc = null;
        if (clearMustChange)
        {
            MustChangePassword = false;
        }
        UpdatedAtUtc = utcNow;
    }

    public void ChangeRole(AdminRole newRole, DateTimeOffset utcNow)
    {
        Role = newRole;
        UpdatedAtUtc = utcNow;
    }

    public void Activate(DateTimeOffset utcNow)
    {
        IsActive = true;
        FailedLoginCount = 0;
        LockoutEndUtc = null;
        UpdatedAtUtc = utcNow;
    }

    public void Deactivate(DateTimeOffset utcNow)
    {
        IsActive = false;
        UpdatedAtUtc = utcNow;
    }

    public void BeginMfaEnrollment(string encryptedPendingSecret, DateTimeOffset expiresAtUtc, DateTimeOffset utcNow)
    {
        if (MfaEnabled)
        {
            throw new DomainException("mfa_already_enabled", "MFA is already enabled for this account.");
        }

        if (string.IsNullOrWhiteSpace(encryptedPendingSecret))
        {
            throw new DomainException("invalid_mfa_secret", "Encrypted pending MFA secret is required.");
        }

        if (expiresAtUtc <= utcNow)
        {
            throw new DomainException("invalid_mfa_expiry", "Pending MFA enrollment expiry must be in the future.");
        }

        PendingEncryptedMfaSecret = encryptedPendingSecret;
        PendingMfaExpiresAtUtc = expiresAtUtc;
        UpdatedAtUtc = utcNow;
    }

    public void CompleteMfaEnrollment(long verifiedTimeStep, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(PendingEncryptedMfaSecret) || !PendingMfaExpiresAtUtc.HasValue)
        {
            throw new DomainException("mfa_enrollment_not_started", "MFA enrollment has not been initiated.");
        }

        if (PendingMfaExpiresAtUtc.Value <= utcNow)
        {
            PendingEncryptedMfaSecret = null;
            PendingMfaExpiresAtUtc = null;
            UpdatedAtUtc = utcNow;
            throw new DomainException("mfa_enrollment_expired", "Pending MFA enrollment has expired. Start enrollment again.");
        }

        EncryptedMfaSecret = PendingEncryptedMfaSecret;
        PendingEncryptedMfaSecret = null;
        PendingMfaExpiresAtUtc = null;
        MfaEnabled = true;
        MfaEnabledAtUtc = utcNow;
        LastUsedTotpTimeStep = verifiedTimeStep;
        UpdatedAtUtc = utcNow;
    }

    public bool TryRecordTotpTimeStep(long timeStep, DateTimeOffset utcNow)
    {
        if (LastUsedTotpTimeStep.HasValue && timeStep <= LastUsedTotpTimeStep.Value)
        {
            return false;
        }

        LastUsedTotpTimeStep = timeStep;
        UpdatedAtUtc = utcNow;
        return true;
    }

    public void DisableMfa(DateTimeOffset utcNow)
    {
        MfaEnabled = false;
        EncryptedMfaSecret = null;
        PendingEncryptedMfaSecret = null;
        PendingMfaExpiresAtUtc = null;
        LastUsedTotpTimeStep = null;
        MfaEnabledAtUtc = null;
        UpdatedAtUtc = utcNow;
    }
}

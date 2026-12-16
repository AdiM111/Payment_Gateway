using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Infrastructure.Security;

public sealed class MfaOptions
{
    public const string SectionName = "Mfa";

    public string Issuer { get; set; } = "PaymentGateway";

    public int ChallengeExpiryMinutes { get; set; } = 5;

    public int PendingEnrollmentExpiryMinutes { get; set; } = 10;

    public int RecoveryCodeCount { get; set; } = 10;

    public int AllowedDriftSteps { get; set; } = 1;

    public int MaxChallengeFailedAttempts { get; set; } = 5;

    public string[] RequiredRoles { get; set; } = ["SuperAdmin", "Admin"];

    /// <summary>
    /// When true, required administrative roles without enrolled MFA receive a setup-restricted token
    /// blocking access to administrative resources until MFA enrollment completes.
    /// </summary>
    public bool EnforceStrictAccess { get; set; }

    /// <summary>
    /// Base64-encoded 32-byte AES-256 key dedicated to encrypting TOTP secrets at rest (bound from Security:MfaEncryptionKey).
    /// </summary>
    public string? MfaEncryptionKey { get; set; }

    public bool IsRoleRequired(AdminRole role) =>
        RequiredRoles.Any(r => string.Equals(r?.Trim(), role.ToString(), StringComparison.OrdinalIgnoreCase));
}

public static class MfaConfigValidator
{
    public static IReadOnlyList<string> Validate(MfaOptions options, string? explicitSecurityKey, bool isDevOrTesting)
    {
        var errors = new List<string>();

        if (options.ChallengeExpiryMinutes < 1 || options.ChallengeExpiryMinutes > 30)
        {
            errors.Add("Mfa:ChallengeExpiryMinutes must be between 1 and 30 minutes.");
        }

        if (options.PendingEnrollmentExpiryMinutes < 2 || options.PendingEnrollmentExpiryMinutes > 60)
        {
            errors.Add("Mfa:PendingEnrollmentExpiryMinutes must be between 2 and 60 minutes.");
        }

        if (!isDevOrTesting)
        {
            var rawKey = !string.IsNullOrWhiteSpace(explicitSecurityKey) ? explicitSecurityKey : options.MfaEncryptionKey;
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                try
                {
                    var keyBytes = Convert.FromBase64String(rawKey.Trim());
                    if (keyBytes.Length != 32)
                    {
                        errors.Add("Security:MfaEncryptionKey must be a 32-byte Base64 AES-256 key.");
                    }
                }
                catch (FormatException)
                {
                    errors.Add("Security:MfaEncryptionKey must be valid Base64.");
                }
            }
        }

        return errors;
    }
}

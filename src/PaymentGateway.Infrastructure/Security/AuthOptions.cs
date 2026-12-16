namespace PaymentGateway.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "PaymentGateway.API";

    public string Audience { get; set; } = "PaymentGateway.AdminConsole";

    public string? SigningKey { get; set; }

    public int AccessTokenLifetimeMinutes { get; set; } = 15;

    public int RefreshTokenLifetimeDays { get; set; } = 7;
}

public sealed class PasswordHashingOptions
{
    public const string SectionName = "PasswordHashing";

    public int Iterations { get; set; } = 310_000;
}

public sealed class LockoutOptions
{
    public const string SectionName = "AuthLockout";

    public int MaxFailedAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;
}

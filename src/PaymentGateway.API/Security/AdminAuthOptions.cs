namespace PaymentGateway.API.Security;

/// <summary>
/// Configuration for privileged admin provisioning authentication.
/// Provisioning secrets must be supplied via User Secrets, environment variables, or a managed secret store.
/// Production deployments must enforce MFA-backed external identity providers.
/// </summary>
public sealed class AdminAuthOptions
{
    public const string SectionName = "AdminAuth";

    public bool Enabled { get; set; }

    public bool AllowStaticProvisioningKey { get; set; }

    public bool RequireMfaInProduction { get; set; } = true;

    public string? ProvisioningKey { get; set; }

    public string? ProvisioningKeyHash { get; set; }
}

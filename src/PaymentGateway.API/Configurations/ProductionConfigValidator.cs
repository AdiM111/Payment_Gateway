using System.Text;
using Microsoft.Extensions.Options;
using PaymentGateway.API.Security;
using PaymentGateway.Infrastructure.Notifications;
using PaymentGateway.Infrastructure.Providers;
using PaymentGateway.Infrastructure.Security;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.Configurations;

/// <summary>
/// Fails startup cleanly in Production and Staging when mandatory security, database, or CORS settings
/// are missing, left as template placeholders, or weakened below safe defaults.
/// Never outputs secret values in diagnostics.
/// </summary>
public static class ProductionConfigValidator
{
    public static void ValidateOrThrow(IServiceProvider services, IHostEnvironment environment)
    {
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        var errors = Validate(services, environment);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Startup blocked in '{environment.EnvironmentName}' due to invalid configuration: " +
                string.Join("; ", errors));
        }
    }

    public static IReadOnlyList<string> Validate(IServiceProvider services, IHostEnvironment environment)
    {
        var errors = new List<string>();
        var configuration = services.GetRequiredService<IConfiguration>();

        var connStr = configuration.GetConnectionString("Payments");
        if (string.IsNullOrWhiteSpace(connStr) || ContainsPlaceholder(connStr))
        {
            errors.Add("ConnectionStrings:Payments must be configured with a real database connection string.");
        }

        var jwt = services.GetRequiredService<IOptions<JwtOptions>>().Value;
        if (string.IsNullOrWhiteSpace(jwt.SigningKey) || Encoding.UTF8.GetByteCount(jwt.SigningKey) < 32)
        {
            errors.Add("Jwt:SigningKey must be supplied via secure configuration and be at least 32 UTF-8 bytes.");
        }

        var credSecurity = services.GetRequiredService<IOptions<MerchantCredentialSecurityOptions>>().Value;
        if (string.IsNullOrWhiteSpace(credSecurity.MerchantCredentialPepper))
        {
            errors.Add("Security:MerchantCredentialPepper is required outside Development/Testing.");
        }

        var webhookEncryption = services.GetRequiredService<IOptions<WebhookSecretEncryptionOptions>>().Value;
        if (string.IsNullOrWhiteSpace(webhookEncryption.WebhookSecretEncryptionKey))
        {
            errors.Add("Security:WebhookSecretEncryptionKey is required to encrypt webhook signing secrets.");
        }
        else
        {
            try
            {
                var keyBytes = Convert.FromBase64String(webhookEncryption.WebhookSecretEncryptionKey);
                if (keyBytes.Length != 32)
                {
                    errors.Add("Security:WebhookSecretEncryptionKey must be a 32-byte Base64 AES-256 key.");
                }
            }
            catch (FormatException)
            {
                errors.Add("Security:WebhookSecretEncryptionKey must be valid Base64.");
            }
        }

        var cors = services.GetRequiredService<IOptions<CorsOptions>>().Value;
        if (cors.AllowedOrigins.Length == 0 ||
            cors.AllowedOrigins.Any(o => string.IsNullOrWhiteSpace(o) || o.Contains('*') || ContainsPlaceholder(o)))
        {
            errors.Add("Cors:AllowedOrigins must list explicit HTTPS origins without wildcards or placeholders.");
        }

        var adminAuth = services.GetRequiredService<IOptions<AdminAuthOptions>>().Value;
        if (environment.IsProduction())
        {
            if (adminAuth.AllowStaticProvisioningKey)
            {
                errors.Add("AdminAuth:AllowStaticProvisioningKey must be false in Production.");
            }

            if (!adminAuth.RequireMfaInProduction)
            {
                errors.Add("AdminAuth:RequireMfaInProduction must remain true in Production.");
            }

            var cookies = services.GetRequiredService<IOptions<CookieAuthOptions>>().Value;
            if (!cookies.ForceSecureCookies)
            {
                errors.Add("AuthCookies:ForceSecureCookies must be true in Production.");
            }

            if (configuration.GetValue<bool>("Swagger:Enabled"))
            {
                errors.Add("Swagger:Enabled must be false in Production.");
            }
        }

        var razorpayOptions = services.GetService<IOptions<RazorpayOptions>>()?.Value;
        if (razorpayOptions is { Enabled: true })
        {
            errors.AddRange(RazorpayConfigValidator.Validate(
                razorpayOptions,
                environment.IsDevelopment() || environment.IsEnvironment("Testing")));
        }

        var emailOptions = services.GetService<IOptions<EmailOptions>>()?.Value;
        if (emailOptions is not null)
        {
            errors.AddRange(EmailConfigValidator.Validate(
                emailOptions,
                environment.IsDevelopment() || environment.IsEnvironment("Testing")));
        }

        var mfaOptions = services.GetService<IOptions<MfaOptions>>()?.Value;
        if (mfaOptions is not null)
        {
            errors.AddRange(MfaConfigValidator.Validate(
                mfaOptions,
                configuration["Security:MfaEncryptionKey"],
                environment.IsDevelopment() || environment.IsEnvironment("Testing")));
        }

        var devSeedOptions = services.GetService<IOptions<DevelopmentAdminSeedOptions>>()?.Value;
        if (devSeedOptions is not null &&
            (devSeedOptions.Enabled ||
             !string.IsNullOrWhiteSpace(devSeedOptions.Email) ||
             !string.IsNullOrWhiteSpace(devSeedOptions.Password)))
        {
            errors.Add("DevSeedAdmin credentials must never be enabled or configured outside Development.");
        }

        return errors;
    }

    private static bool ContainsPlaceholder(string value) =>
        value.Contains('<') && value.Contains('>');
}

using Microsoft.Extensions.Options;
using PaymentGateway.Infrastructure.Providers;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Worker.Configurations;

/// <summary>
/// Fails worker startup cleanly outside Development/Testing when mandatory database or encryption configuration
/// is missing or left as template placeholders. Never outputs secret values in diagnostics.
/// </summary>
public static class WorkerConfigValidator
{
    public static void ValidateOrThrow(IServiceProvider services, IHostEnvironment environment)
    {
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        var errors = Validate(services);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Worker startup blocked in '{environment.EnvironmentName}' due to invalid configuration: " +
                string.Join("; ", errors));
        }
    }

    public static IReadOnlyList<string> Validate(IServiceProvider services)
    {
        var errors = new List<string>();
        var configuration = services.GetRequiredService<IConfiguration>();

        var connStr = configuration.GetConnectionString("Payments");
        if (string.IsNullOrWhiteSpace(connStr) || (connStr.Contains('<') && connStr.Contains('>')))
        {
            errors.Add("ConnectionStrings:Payments must be configured with a real database connection string.");
        }

        var webhookEncryption = services.GetRequiredService<IOptions<WebhookSecretEncryptionOptions>>().Value;
        if (string.IsNullOrWhiteSpace(webhookEncryption.WebhookSecretEncryptionKey))
        {
            errors.Add("Security:WebhookSecretEncryptionKey is required to sign outbound webhooks.");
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

        var razorpayOptions = services.GetService<IOptions<RazorpayOptions>>()?.Value;
        if (razorpayOptions is { Enabled: true })
        {
            errors.AddRange(RazorpayConfigValidator.Validate(razorpayOptions, isDevOrTesting: false));
        }

        return errors;
    }
}

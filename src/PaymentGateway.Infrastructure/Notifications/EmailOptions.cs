namespace PaymentGateway.Infrastructure.Notifications;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>
    /// Supported providers: "DevelopmentLog" (Dev/Testing default) or "SendGrid".
    /// </summary>
    public string Provider { get; set; } = "DevelopmentLog";

    public string SenderEmail { get; set; } = string.Empty;

    public string SenderName { get; set; } = "Payment Gateway Security";

    public string PublicBaseUrl { get; set; } = string.Empty;

    public int PasswordResetTokenExpiryMinutes { get; set; } = 30;

    public int TimeoutSeconds { get; set; } = 15;

    public int MaxRetries { get; set; } = 2;

    public SendGridEmailOptions SendGrid { get; set; } = new();
}

public sealed class SendGridEmailOptions
{
    public string ApiKey { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = "https://api.sendgrid.com/v3/";
}

public static class EmailConfigValidator
{
    public static IReadOnlyList<string> Validate(EmailOptions options, bool isDevOrTesting)
    {
        var errors = new List<string>();
        var provider = options.Provider?.Trim() ?? string.Empty;

        if (!string.Equals(provider, "DevelopmentLog", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(provider, "SendGrid", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Email:Provider must be 'DevelopmentLog' or 'SendGrid'.");
        }

        if (options.PasswordResetTokenExpiryMinutes < 5 || options.PasswordResetTokenExpiryMinutes > 120)
        {
            errors.Add("Email:PasswordResetTokenExpiryMinutes must be between 5 and 120 minutes.");
        }

        if (options.TimeoutSeconds < 1 || options.TimeoutSeconds > 60)
        {
            errors.Add("Email:TimeoutSeconds must be between 1 and 60 seconds.");
        }

        if (!isDevOrTesting && string.Equals(provider, "SendGrid", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(options.SenderEmail) || ContainsPlaceholder(options.SenderEmail))
            {
                errors.Add("Email:SenderEmail must be configured when using SendGrid.");
            }

            if (string.IsNullOrWhiteSpace(options.PublicBaseUrl) ||
                ContainsPlaceholder(options.PublicBaseUrl) ||
                !Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var pubUri) ||
                !string.Equals(pubUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Email:PublicBaseUrl must be a valid HTTPS origin when using SendGrid outside Development/Testing.");
            }

            if (string.IsNullOrWhiteSpace(options.SendGrid.ApiKey) || ContainsPlaceholder(options.SendGrid.ApiKey))
            {
                errors.Add("Email:SendGrid:ApiKey is required when Email:Provider is 'SendGrid'.");
            }

            if (!Uri.TryCreate(options.SendGrid.BaseUrl, UriKind.Absolute, out var sgUri) ||
                !string.Equals(sgUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Email:SendGrid:BaseUrl must be a valid HTTPS URL.");
            }
        }

        return errors;
    }

    private static bool ContainsPlaceholder(string value) =>
        value.Contains('<') && value.Contains('>');
}

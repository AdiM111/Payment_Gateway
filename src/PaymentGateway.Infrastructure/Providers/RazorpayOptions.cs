namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Strongly typed Razorpay Sandbox/Live configuration options.
/// Never store KeySecret or WebhookSecret in source control or database rows.
/// </summary>
public sealed class RazorpayOptions
{
    public const string SectionName = "Providers:Razorpay";

    public bool Enabled { get; set; }

    /// <summary>
    /// Explicit environment separation: "Sandbox" (requires rzp_test_*) or "Live" (requires rzp_live_*).
    /// </summary>
    public string Mode { get; set; } = "Sandbox";

    public string BaseUrl { get; set; } = "https://api.razorpay.com/v1/";

    public string KeyId { get; set; } = string.Empty;

    public string KeySecret { get; set; } = string.Empty;

    public string WebhookSecret { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 15;

    public int MaxSafeGetRetries { get; set; } = 2;

    public string CheckoutScriptUrl { get; set; } = "https://checkout.razorpay.com/v1/checkout.js";

    public bool IsSandbox => string.Equals(Mode?.Trim(), "Sandbox", StringComparison.OrdinalIgnoreCase);

    public bool IsLive => string.Equals(Mode?.Trim(), "Live", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Validates Razorpay configuration safely at startup without exposing secret values.
/// </summary>
public static class RazorpayConfigValidator
{
    public static IReadOnlyList<string> Validate(RazorpayOptions options, bool isDevOrTesting)
    {
        var errors = new List<string>();
        if (!options.Enabled)
        {
            return errors;
        }

        if (!options.IsSandbox && !options.IsLive)
        {
            errors.Add("Providers:Razorpay:Mode must be 'Sandbox' or 'Live'.");
        }

        // Phase 7.13 allows Sandbox only until live-money rollout is explicitly authorized.
        if (options.IsLive)
        {
            errors.Add("Providers:Razorpay:Mode 'Live' is restricted; only 'Sandbox' mode is permitted in this release.");
        }

        if (string.IsNullOrWhiteSpace(options.KeyId) || ContainsPlaceholder(options.KeyId))
        {
            errors.Add("Providers:Razorpay:KeyId is required when Razorpay is enabled.");
        }
        else if (options.IsSandbox && !options.KeyId.StartsWith("rzp_test_", StringComparison.Ordinal))
        {
            errors.Add("Providers:Razorpay:KeyId must use a Sandbox test prefix ('rzp_test_') when Mode is 'Sandbox'.");
        }

        if (string.IsNullOrWhiteSpace(options.KeySecret) || ContainsPlaceholder(options.KeySecret))
        {
            errors.Add("Providers:Razorpay:KeySecret is required when Razorpay is enabled.");
        }

        if (string.IsNullOrWhiteSpace(options.WebhookSecret) || ContainsPlaceholder(options.WebhookSecret))
        {
            errors.Add("Providers:Razorpay:WebhookSecret is required when Razorpay is enabled.");
        }

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUri) ||
            (!isDevOrTesting && !string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add("Providers:Razorpay:BaseUrl must be a valid HTTPS URL.");
        }

        if (options.TimeoutSeconds < 1 || options.TimeoutSeconds > 120)
        {
            errors.Add("Providers:Razorpay:TimeoutSeconds must be between 1 and 120 seconds.");
        }

        if (!Uri.TryCreate(options.CheckoutScriptUrl, UriKind.Absolute, out var checkoutUri) ||
            !string.Equals(checkoutUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Providers:Razorpay:CheckoutScriptUrl must be a valid HTTPS URL.");
        }

        return errors;
    }

    private static bool ContainsPlaceholder(string value) =>
        value.Contains('<') && value.Contains('>');
}

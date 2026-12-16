using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Exceptions;
using Microsoft.Extensions.Options;

namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Resolves configured IPaymentProvider instances cleanly by normalized provider name.
/// </summary>
public sealed class PaymentProviderResolver : IPaymentProviderResolver
{
    private readonly IReadOnlyDictionary<string, IPaymentProvider> _providers;

    public PaymentProviderResolver(IEnumerable<IPaymentProvider> providers)
    {
        _providers = providers.ToDictionary(
            p => p.ProviderName.Trim().ToLowerInvariant(),
            p => p,
            StringComparer.OrdinalIgnoreCase);
    }

    public IPaymentProvider Resolve(string? providerName)
    {
        var key = string.IsNullOrWhiteSpace(providerName)
            ? "mock"
            : providerName.Trim().ToLowerInvariant();

        if (_providers.TryGetValue(key, out var provider))
        {
            return provider;
        }

        throw new DomainException(
            "unsupported_payment_provider",
            $"Payment provider '{key}' is not registered or supported.");
    }
}

/// <summary>
/// Builds non-secret frontend checkout configuration for Razorpay Standard Checkout.
/// Never exposes Razorpay KeySecret or WebhookSecret.
/// </summary>
public sealed class RazorpayCheckoutSessionBuilder : IProviderCheckoutSessionBuilder
{
    private readonly IOptionsMonitor<RazorpayOptions> _razorpayOptions;

    public RazorpayCheckoutSessionBuilder(IOptionsMonitor<RazorpayOptions> razorpayOptions)
    {
        _razorpayOptions = razorpayOptions;
    }

    public ProviderCheckoutSessionDto? BuildCheckoutSession(
        string providerName,
        string? providerOrderId,
        long amountMinorUnits,
        string currencyCode,
        string paymentStatus)
    {
        if (!string.Equals(providerName, "razorpay", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(paymentStatus, "RequiresAction", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(providerOrderId))
        {
            return null;
        }

        var opts = _razorpayOptions.CurrentValue;
        if (string.IsNullOrWhiteSpace(opts.KeyId))
        {
            return null;
        }

        return new ProviderCheckoutSessionDto(
            Provider: "razorpay",
            OrderId: providerOrderId,
            PublishableKeyId: opts.KeyId,
            AmountMinorUnits: amountMinorUnits,
            Currency: currencyCode,
            CheckoutScriptUrl: opts.CheckoutScriptUrl,
            Mode: opts.IsSandbox ? "sandbox" : "live");
    }
}

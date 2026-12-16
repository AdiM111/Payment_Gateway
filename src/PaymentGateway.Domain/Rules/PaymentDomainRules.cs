using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Rules;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Rules;

/// <summary>
/// Enforces that a merchant accepts payments in the requested currency.
/// </summary>
public sealed class MerchantMustAllowCurrencyRule : IBusinessRule
{
    private readonly IReadOnlyCollection<string> _allowedCurrencies;
    private readonly string _requestedCurrency;

    public MerchantMustAllowCurrencyRule(IReadOnlyCollection<string> allowedCurrencies, string requestedCurrency)
    {
        _allowedCurrencies = allowedCurrencies;
        _requestedCurrency = requestedCurrency;
    }

    public string Code => "currency_not_allowed_for_merchant";

    public string Message => $"Merchant is not enabled to process payments in '{_requestedCurrency}'.";

    public bool IsBroken() => !_allowedCurrencies.Contains(_requestedCurrency, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Enforces that a refund does not exceed the payment's remaining refundable minor units.
/// </summary>
public sealed class RefundMustNotExceedRefundableBalanceRule : IBusinessRule
{
    private readonly long _refundAmountMinorUnits;
    private readonly long _remainingRefundableMinorUnits;

    public RefundMustNotExceedRefundableBalanceRule(
        long refundAmountMinorUnits,
        long remainingRefundableMinorUnits)
    {
        _refundAmountMinorUnits = refundAmountMinorUnits;
        _remainingRefundableMinorUnits = remainingRefundableMinorUnits;
    }

    public string Code => "refund_exceeds_refundable_balance";

    public string Message =>
        $"Refund amount ({_refundAmountMinorUnits}) exceeds remaining refundable balance ({_remainingRefundableMinorUnits}).";

    public bool IsBroken() => _refundAmountMinorUnits <= 0 || _refundAmountMinorUnits > _remainingRefundableMinorUnits;
}

/// <summary>
/// Enforces that a payment is in a refundable status before creating or applying a refund.
/// </summary>
public sealed class PaymentMustBeRefundableRule : IBusinessRule
{
    private readonly PaymentStatus _status;

    public PaymentMustBeRefundableRule(PaymentStatus status)
    {
        _status = status;
    }

    public string Code => "payment_not_refundable";

    public string Message => $"Payment in status '{_status}' cannot be refunded.";

    public bool IsBroken() =>
        _status is not PaymentStatus.Captured and not PaymentStatus.PartiallyRefunded;
}

/// <summary>
/// Enforces that outbound webhook endpoints use HTTPS (with optional localhost allowance for development only).
/// </summary>
public sealed class WebhookUrlMustBeValidHttpsRule : IBusinessRule
{
    private readonly string _url;

    public WebhookUrlMustBeValidHttpsRule(string url)
    {
        _url = url;
    }

    public string Code => "invalid_webhook_url";

    public string Message => "Merchant webhook endpoint URL must be a valid absolute HTTPS URI.";

    public bool IsBroken() =>
        !Uri.TryCreate(_url, UriKind.Absolute, out var uri) ||
        !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}

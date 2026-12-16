using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.ValueObjects;

/// <summary>
/// Validated ISO 4217 currency code with explicit decimal exponent handling.
/// </summary>
public sealed class Currency : ValueObject
{
    private static readonly Dictionary<string, int> SupportedExponents = new(StringComparer.Ordinal)
    {
        // Zero-decimal currencies
        ["BIF"] = 0,
        ["CLP"] = 0,
        ["DJF"] = 0,
        ["GNF"] = 0,
        ["ISK"] = 0,
        ["JPY"] = 0,
        ["KMF"] = 0,
        ["KRW"] = 0,
        ["PYG"] = 0,
        ["RWF"] = 0,
        ["UGX"] = 0,
        ["VND"] = 0,
        ["VUV"] = 0,
        ["XAF"] = 0,
        ["XOF"] = 0,
        ["XPF"] = 0,

        // Two-decimal currencies
        ["AED"] = 2,
        ["AUD"] = 2,
        ["BRL"] = 2,
        ["CAD"] = 2,
        ["CHF"] = 2,
        ["CNY"] = 2,
        ["DKK"] = 2,
        ["EUR"] = 2,
        ["GBP"] = 2,
        ["HKD"] = 2,
        ["IDR"] = 2,
        ["ILS"] = 2,
        ["INR"] = 2,
        ["MXN"] = 2,
        ["MYR"] = 2,
        ["NOK"] = 2,
        ["NZD"] = 2,
        ["PHP"] = 2,
        ["PLN"] = 2,
        ["QAR"] = 2,
        ["SAR"] = 2,
        ["SEK"] = 2,
        ["SGD"] = 2,
        ["THB"] = 2,
        ["TRY"] = 2,
        ["TWD"] = 2,
        ["USD"] = 2,
        ["ZAR"] = 2,

        // Three-decimal currencies
        ["BHD"] = 3,
        ["IQD"] = 3,
        ["JOD"] = 3,
        ["KWD"] = 3,
        ["LYD"] = 3,
        ["OMR"] = 3,
        ["TND"] = 3
    };

    public string Code { get; }

    public int Exponent { get; }

    private Currency(string code, int exponent)
    {
        Code = code;
        Exponent = exponent;
    }

    public static Currency FromCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new DomainException("invalid_currency", "Currency code is required.");
        }

        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != 3 || !normalized.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException("invalid_currency", $"Currency code '{code}' must be a 3-letter ISO 4217 code.");
        }

        if (!SupportedExponents.TryGetValue(normalized, out var exponent))
        {
            throw new DomainException("unsupported_currency", $"Currency '{normalized}' is not configured in the ISO 4217 registry.");
        }

        return new Currency(normalized, exponent);
    }

    public static bool IsSupported(string code) =>
        !string.IsNullOrWhiteSpace(code) &&
        SupportedExponents.ContainsKey(code.Trim().ToUpperInvariant());

    public decimal ToMajorUnits(long minorUnits)
    {
        var divisor = (decimal)Math.Pow(10, Exponent);
        return minorUnits / divisor;
    }

    public long FromMajorUnits(decimal majorUnits)
    {
        var multiplier = (decimal)Math.Pow(10, Exponent);
        var scaled = majorUnits * multiplier;
        if (scaled != decimal.Truncate(scaled))
        {
            throw new DomainException(
                "invalid_currency_precision",
                $"Amount {majorUnits} exceeds the {Exponent}-decimal precision for {Code}.");
        }

        return checked((long)scaled);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Code;
        yield return Exponent;
    }

    public override string ToString() => Code;
}

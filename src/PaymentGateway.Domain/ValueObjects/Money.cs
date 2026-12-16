using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.ValueObjects;

/// <summary>
/// Immutable monetary amount represented strictly in integer minor units plus a validated ISO 4217 currency.
/// </summary>
public sealed class Money : ValueObject
{
    public long MinorUnits { get; }

    public Currency Currency { get; }

    private Money()
    {
        Currency = null!;
    }

    private Money(long minorUnits, Currency currency)
    {
        MinorUnits = minorUnits;
        Currency = currency;
    }

    public static Money Positive(long minorUnits, Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);

        if (minorUnits <= 0)
        {
            throw new DomainException("invalid_money_amount", "Monetary amount must be greater than zero minor units.");
        }

        return new Money(minorUnits, currency);
    }

    public static Money NonNegative(long minorUnits, Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);

        if (minorUnits < 0)
        {
            throw new DomainException("invalid_money_amount", "Monetary amount cannot be negative.");
        }

        return new Money(minorUnits, currency);
    }

    public static Money Zero(Currency currency) => NonNegative(0, currency);

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(checked(MinorUnits + other.MinorUnits), Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        if (other.MinorUnits > MinorUnits)
        {
            throw new DomainException("insufficient_money_amount", "Resulting monetary amount cannot be negative.");
        }

        return new Money(MinorUnits - other.MinorUnits, Currency);
    }

    public decimal ToMajorUnits() => Currency.ToMajorUnits(MinorUnits);

    private void EnsureSameCurrency(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (Currency != other.Currency)
        {
            throw new DomainException(
                "currency_mismatch",
                $"Cannot combine money in '{Currency.Code}' with '{other.Currency.Code}'.");
        }
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return MinorUnits;
        yield return Currency;
    }

    public override string ToString() => $"{MinorUnits} {Currency.Code}";
}

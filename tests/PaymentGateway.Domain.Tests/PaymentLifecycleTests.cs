using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Events;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Tests;

public sealed class PaymentLifecycleTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Currency_ShouldHandleExplicitIso4217Exponents()
    {
        var jpy = Currency.FromCode("jpy");
        var usd = Currency.FromCode("USD");
        var kwd = Currency.FromCode("KWD");

        Assert.Equal("JPY", jpy.Code);
        Assert.Equal(0, jpy.Exponent);
        Assert.Equal(500m, jpy.ToMajorUnits(500));

        Assert.Equal(2, usd.Exponent);
        Assert.Equal(12.34m, usd.ToMajorUnits(1234));

        Assert.Equal(3, kwd.Exponent);
        Assert.Equal(1.250m, kwd.ToMajorUnits(1250));
    }

    [Theory]
    [InlineData("")]
    [InlineData("US")]
    [InlineData("US1")]
    [InlineData("ZZZ")]
    public void Currency_WhenInvalidOrUnsupported_ShouldThrowDomainException(string code)
    {
        Assert.Throws<DomainException>(() => Currency.FromCode(code));
    }

    [Fact]
    public void Currency_FromMajorUnits_WhenPrecisionExceedsExponent_ShouldThrowDomainException()
    {
        var jpy = Currency.FromCode("JPY");
        var usd = Currency.FromCode("USD");

        Assert.Throws<DomainException>(() => jpy.FromMajorUnits(10.5m));
        Assert.Throws<DomainException>(() => usd.FromMajorUnits(10.123m));
    }

    [Fact]
    public void Money_Positive_WhenZeroOrNegative_ShouldThrowDomainException()
    {
        var usd = Currency.FromCode("USD");

        Assert.Throws<DomainException>(() => Money.Positive(0, usd));
        Assert.Throws<DomainException>(() => Money.Positive(-100, usd));
    }

    [Fact]
    public void Money_AddDifferentCurrencies_ShouldThrowDomainException()
    {
        var usd = Money.Positive(1000, Currency.FromCode("USD"));
        var eur = Money.Positive(1000, Currency.FromCode("EUR"));

        Assert.Throws<DomainException>(() => usd.Add(eur));
    }

    [Fact]
    public void Payment_Create_ShouldInitializeCreatedStatusOpaqueIdAndDomainEvent()
    {
        var merchantId = Guid.NewGuid();
        var amount = Money.Positive(2500, Currency.FromCode("USD"));

        var payment = Payment.Create(merchantId, amount, "MockPsp", FixedNow, "ord-1001");

        Assert.StartsWith("pay_", payment.PublicId, StringComparison.Ordinal);
        Assert.Equal(PaymentStatus.Created, payment.Status);
        Assert.Equal(2500, payment.Amount.MinorUnits);
        Assert.Equal("USD", payment.Amount.Currency.Code);
        Assert.Equal("mockpsp", payment.Provider);
        Assert.Equal(FixedNow, payment.CreatedAtUtc);
        Assert.Contains(payment.DomainEvents, e => e is PaymentCreatedDomainEvent);
    }

    [Fact]
    public void Payment_ValidLifecycleTransitions_ShouldSucceed()
    {
        var payment = Payment.Create(
            Guid.NewGuid(),
            Money.Positive(5000, Currency.FromCode("USD")),
            "mock",
            FixedNow);

        payment.MarkRequiresAction("psp_ref_1", "requires_action", FixedNow.AddSeconds(1));
        Assert.Equal(PaymentStatus.RequiresAction, payment.Status);

        payment.MarkProcessing("psp_ref_1", "processing", FixedNow.AddSeconds(2));
        Assert.Equal(PaymentStatus.Processing, payment.Status);

        payment.Authorize("psp_ref_1", "authorized", FixedNow.AddSeconds(3));
        Assert.Equal(PaymentStatus.Authorized, payment.Status);
        Assert.Equal(FixedNow.AddSeconds(3), payment.AuthorizedAtUtc);

        payment.Capture(5000, "psp_ref_1", "captured", FixedNow.AddSeconds(4));
        Assert.Equal(PaymentStatus.Captured, payment.Status);
        Assert.Equal(5000, payment.CapturedMinorUnits);
        Assert.Equal(FixedNow.AddSeconds(4), payment.CapturedAtUtc);
    }

    [Fact]
    public void Payment_AuthorizedToCancelled_ShouldSucceed()
    {
        var payment = Payment.Create(
            Guid.NewGuid(),
            Money.Positive(1000, Currency.FromCode("EUR")),
            "mock",
            FixedNow);

        payment.Authorize("psp_auth_1", "authorized", FixedNow.AddSeconds(1));
        payment.Cancel("cancelled", FixedNow.AddSeconds(2));

        Assert.Equal(PaymentStatus.Cancelled, payment.Status);
        Assert.Equal(FixedNow.AddSeconds(2), payment.CancelledAtUtc);
    }

    [Theory]
    [InlineData(PaymentStatus.Created, PaymentStatus.Refunded)]
    [InlineData(PaymentStatus.Created, PaymentStatus.PartiallyRefunded)]
    [InlineData(PaymentStatus.Authorized, PaymentStatus.PartiallyRefunded)]
    public void Payment_InvalidTransitions_ShouldThrowInvalidPaymentStateTransitionException(
        PaymentStatus initialTarget,
        PaymentStatus invalidTarget)
    {
        var payment = Payment.Create(
            Guid.NewGuid(),
            Money.Positive(2000, Currency.FromCode("USD")),
            "mock",
            FixedNow);

        if (initialTarget == PaymentStatus.Authorized)
        {
            payment.Authorize("ref_1", "authorized", FixedNow.AddSeconds(1));
        }

        if (invalidTarget is PaymentStatus.Refunded or PaymentStatus.PartiallyRefunded)
        {
            var refund = Refund.Create(
                payment.Id,
                payment.MerchantId,
                Money.Positive(500, Currency.FromCode("USD")),
                "idem_1",
                FixedNow.AddSeconds(2));

            Assert.Throws<BusinessRuleValidationException>(() =>
                payment.ApplySucceededRefund(refund, FixedNow.AddSeconds(3)));
        }

        Assert.False(Payment.CanTransition(payment.Status, invalidTarget));
    }

    [Fact]
    public void Payment_TerminalStates_ShouldRejectFurtherTransitions()
    {
        var failedPayment = Payment.Create(
            Guid.NewGuid(),
            Money.Positive(1000, Currency.FromCode("USD")),
            "mock",
            FixedNow);
        failedPayment.Fail("declined", "Insufficient funds", null, "failed", FixedNow.AddSeconds(1));

        Assert.Throws<InvalidPaymentStateTransitionException>(() =>
            failedPayment.Authorize("ref", "authorized", FixedNow.AddSeconds(2)));
        Assert.Throws<InvalidPaymentStateTransitionException>(() =>
            failedPayment.Cancel("cancelled", FixedNow.AddSeconds(2)));

        var cancelledPayment = Payment.Create(
            Guid.NewGuid(),
            Money.Positive(1000, Currency.FromCode("USD")),
            "mock",
            FixedNow);
        cancelledPayment.Cancel("cancelled", FixedNow.AddSeconds(1));

        Assert.Throws<InvalidPaymentStateTransitionException>(() =>
            cancelledPayment.Capture(1000, "ref", "captured", FixedNow.AddSeconds(2)));
    }

    [Fact]
    public void Payment_And_Refund_ShouldTrackPartialAndFullRefundsWithoutErasingOriginalAmount()
    {
        var usd = Currency.FromCode("USD");
        var payment = Payment.Create(Guid.NewGuid(), Money.Positive(10000, usd), "mock", FixedNow);
        payment.Capture(10000, "psp_cap_1", "captured", FixedNow.AddSeconds(1));

        var firstRefund = payment.CreateRefund(Money.Positive(4000, usd), "idem_ref_1", FixedNow.AddSeconds(2), "Partial");
        Assert.Equal(RefundStatus.Created, firstRefund.Status);

        firstRefund.MarkPending("psp_ref_1", FixedNow.AddSeconds(3));
        firstRefund.MarkSucceeded("psp_ref_1", FixedNow.AddSeconds(4));
        payment.ApplySucceededRefund(firstRefund, FixedNow.AddSeconds(4));

        Assert.Equal(PaymentStatus.PartiallyRefunded, payment.Status);
        Assert.Equal(10000, payment.Amount.MinorUnits);
        Assert.Equal(10000, payment.CapturedMinorUnits);
        Assert.Equal(4000, payment.RefundedMinorUnits);
        Assert.Equal(6000, payment.RemainingRefundableMinorUnits);

        // Over-refund must be rejected
        Assert.Throws<BusinessRuleValidationException>(() =>
            payment.CreateRefund(Money.Positive(6001, usd), "idem_ref_over", FixedNow.AddSeconds(5)));

        var secondRefund = payment.CreateRefund(Money.Positive(6000, usd), "idem_ref_2", FixedNow.AddSeconds(6), "Remaining");
        secondRefund.MarkSucceeded("psp_ref_2", FixedNow.AddSeconds(7));
        payment.ApplySucceededRefund(secondRefund, FixedNow.AddSeconds(7));

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.Equal(10000, payment.RefundedMinorUnits);
        Assert.Equal(0, payment.RemainingRefundableMinorUnits);
    }

    [Fact]
    public void Payment_CreateRefund_WhenCurrencyMismatches_ShouldThrowDomainException()
    {
        var payment = Payment.Create(
            Guid.NewGuid(),
            Money.Positive(5000, Currency.FromCode("USD")),
            "mock",
            FixedNow);
        payment.Capture(5000, "psp_cap_1", "captured", FixedNow.AddSeconds(1));

        Assert.Throws<DomainException>(() =>
            payment.CreateRefund(Money.Positive(1000, Currency.FromCode("EUR")), "idem_1", FixedNow.AddSeconds(2)));
    }
}

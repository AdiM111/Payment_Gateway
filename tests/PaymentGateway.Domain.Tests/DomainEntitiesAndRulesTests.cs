using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.Rules;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Tests;

public sealed class DomainEntitiesAndRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CurrencyAndMoney_ShouldHandleZeroTwoAndThreeDecimalExponentsAndEnforceInvariants()
    {
        var jpy = Currency.FromCode("jpy");
        var usd = Currency.FromCode("USD");
        var bhd = Currency.FromCode("bhd");

        Assert.Equal(0, jpy.Exponent);
        Assert.Equal(2, usd.Exponent);
        Assert.Equal(3, bhd.Exponent);
        Assert.True(Currency.IsSupported("inr"));
        Assert.False(Currency.IsSupported("XXX"));

        Assert.Equal(500m, jpy.ToMajorUnits(500));
        Assert.Equal(12.34m, usd.ToMajorUnits(1234));
        Assert.Equal(1.234m, bhd.ToMajorUnits(1234));

        Assert.Equal(500, jpy.FromMajorUnits(500m));
        Assert.Equal(1234, usd.FromMajorUnits(12.34m));
        Assert.Equal(1234, bhd.FromMajorUnits(1.234m));

        Assert.Throws<DomainException>(() => jpy.FromMajorUnits(10.5m));
        Assert.Throws<DomainException>(() => usd.FromMajorUnits(10.123m));
        Assert.Throws<DomainException>(() => Currency.FromCode(""));
        Assert.Throws<DomainException>(() => Currency.FromCode("US"));
        Assert.Throws<DomainException>(() => Currency.FromCode("ZZZ"));

        var m1 = Money.Positive(1000, usd);
        var m2 = Money.Positive(250, usd);
        Assert.Equal(1250, m1.Add(m2).MinorUnits);
        Assert.Equal(750, m1.Subtract(m2).MinorUnits);
        Assert.Equal(0, Money.Zero(usd).MinorUnits);
        Assert.Equal("1000 USD", m1.ToString());

        Assert.Throws<DomainException>(() => Money.Positive(0, usd));
        Assert.Throws<DomainException>(() => Money.Positive(-1, usd));
        Assert.Throws<DomainException>(() => Money.NonNegative(-5, usd));
        Assert.Throws<DomainException>(() => m2.Subtract(m1));
        Assert.Throws<DomainException>(() => m1.Add(Money.Positive(100, jpy)));
    }

    [Fact]
    public void OpaqueIdAndDomainRules_ShouldValidateAllConstraints()
    {
        var id = OpaqueId.Generate("pay");
        Assert.StartsWith("pay_", id, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => OpaqueId.Generate(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => OpaqueId.Generate("pay", 8));

        var allowRule = new MerchantMustAllowCurrencyRule(["USD", "INR"], "eur");
        Assert.True(allowRule.IsBroken());
        Assert.False(new MerchantMustAllowCurrencyRule(["USD", "INR"], "inr").IsBroken());

        var refundLimitRule = new RefundMustNotExceedRefundableBalanceRule(600, 500);
        Assert.True(refundLimitRule.IsBroken());
        Assert.True(new RefundMustNotExceedRefundableBalanceRule(0, 500).IsBroken());
        Assert.False(new RefundMustNotExceedRefundableBalanceRule(500, 500).IsBroken());

        Assert.False(new PaymentMustBeRefundableRule(PaymentStatus.Captured).IsBroken());
        Assert.False(new PaymentMustBeRefundableRule(PaymentStatus.PartiallyRefunded).IsBroken());
        Assert.True(new PaymentMustBeRefundableRule(PaymentStatus.Authorized).IsBroken());

        Assert.False(new WebhookUrlMustBeValidHttpsRule("https://hooks.merchant.com/events").IsBroken());
        Assert.True(new WebhookUrlMustBeValidHttpsRule("http://hooks.merchant.com/events").IsBroken());
    }

    [Fact]
    public void MerchantAndApiCredential_ShouldEnforceLifecyclePoliciesAndExpiry()
    {
        var usd = Currency.FromCode("USD");
        var eur = Currency.FromCode("EUR");

        Assert.Throws<DomainException>(() => Merchant.Create(" ", [usd], Now));
        Assert.Throws<DomainException>(() => Merchant.Create("Shop", [], Now));

        var merchant = Merchant.Create("Acme Shop", [usd], Now, "mock");
        Assert.StartsWith("mrc_", merchant.PublicId, StringComparison.Ordinal);
        Assert.True(merchant.AllowsCurrency("usd"));
        merchant.AllowCurrency(eur, Now.AddMinutes(1));
        Assert.True(merchant.AllowsCurrency("EUR"));

        merchant.UpdatePaymentPolicies(100_000, ["checkout.example.com"], Now.AddMinutes(2));
        Assert.True(merchant.IsReturnDomainAllowed("checkout.example.com"));
        Assert.True(merchant.IsReturnDomainAllowed("pay.checkout.example.com"));
        Assert.False(merchant.IsReturnDomainAllowed("evil.com"));
        Assert.Throws<DomainException>(() => merchant.UpdatePaymentPolicies(0, null, Now));

        var cred = merchant.IssueCredential("Primary Key", "pg_test_1234", "hash_abc", "payments:read payments:write", Now, Now.AddDays(30));
        Assert.True(cred.IsActive(Now.AddDays(1)));
        Assert.False(cred.IsActive(Now.AddDays(31)));
        cred.MarkUsed(Now.AddHours(1));
        cred.Revoke(Now.AddHours(2));
        Assert.False(cred.IsActive(Now.AddHours(2)));

        Assert.Throws<DomainException>(() => ApiCredential.Create(Guid.Empty, "n", "p", "h", "s", Now));
        Assert.Throws<DomainException>(() => ApiCredential.Create(merchant.Id, " ", "p", "h", "s", Now));
        Assert.Throws<DomainException>(() => ApiCredential.Create(merchant.Id, "n", " ", "h", "s", Now));
        Assert.Throws<DomainException>(() => ApiCredential.Create(merchant.Id, "n", "p", " ", "s", Now));
        Assert.Throws<DomainException>(() => ApiCredential.Create(merchant.Id, "n", "p", "h", "s", Now, Now.AddMinutes(-1)));

        merchant.Suspend(Now.AddMinutes(3));
        Assert.Throws<DomainException>(() => merchant.IssueCredential("Suspended Key", "pg_test_5678", "h", "s", Now));
        merchant.Activate(Now.AddMinutes(4));
        merchant.UpdateDetails("Acme Global", [usd, eur], "razorpay", Now.AddMinutes(5));
        merchant.Close(Now.AddMinutes(6));
        Assert.Throws<DomainException>(() => merchant.UpdateDetails("Renamed", [usd], "mock", Now.AddMinutes(7)));
        Assert.Throws<DomainException>(() => merchant.Suspend(Now.AddMinutes(7)));
        Assert.Throws<DomainException>(() => merchant.Activate(Now.AddMinutes(7)));
    }

    [Fact]
    public void AdminUserMfaChallengeOutboxAndTokens_ShouldEnforceStateAndValidationInvariants()
    {
        Assert.Throws<DomainException>(() => AdminUser.Create("", "a@b.com", "h", "s", AdminRole.Admin, Now));
        Assert.Throws<DomainException>(() => AdminUser.Create("Name", "invalid-email", "h", "s", AdminRole.Admin, Now));
        Assert.Throws<DomainException>(() => AdminUser.Create("Name", "a@b.com", "", "s", AdminRole.Admin, Now));

        var admin = AdminUser.Create("Ops Admin", "ops@gateway.test", "hash1", "salt1", AdminRole.Admin, Now, mustChangePassword: true);
        admin.RecordFailedLogin(3, TimeSpan.FromMinutes(15), Now);
        admin.RecordFailedLogin(3, TimeSpan.FromMinutes(15), Now.AddSeconds(10));
        Assert.False(admin.IsLockedOut(Now.AddSeconds(11)));
        admin.RecordFailedLogin(3, TimeSpan.FromMinutes(15), Now.AddSeconds(20));
        Assert.True(admin.IsLockedOut(Now.AddMinutes(5)));

        admin.UpdatePassword("hash2", "salt2", Now.AddMinutes(20));
        Assert.False(admin.MustChangePassword);
        Assert.False(admin.IsLockedOut(Now.AddMinutes(20)));

        admin.BeginMfaEnrollment("v1:pending", Now.AddMinutes(30), Now.AddMinutes(21));
        Assert.Throws<DomainException>(() => admin.CompleteMfaEnrollment(100, Now.AddMinutes(31)));
        admin.BeginMfaEnrollment("v1:pending2", Now.AddMinutes(40), Now.AddMinutes(32));
        admin.CompleteMfaEnrollment(200, Now.AddMinutes(33));
        Assert.True(admin.MfaEnabled);
        Assert.False(admin.TryRecordTotpTimeStep(200, Now.AddMinutes(34)));
        Assert.True(admin.TryRecordTotpTimeStep(201, Now.AddMinutes(35)));
        admin.DisableMfa(Now.AddMinutes(36));
        Assert.False(admin.MfaEnabled);

        var outbox = OutboxMessage.Create("Payment", Guid.NewGuid(), "payment.captured", "{\"status\":\"Captured\"}", Now, "corr-1");
        outbox.MarkFailed("Transient timeout", Now.AddSeconds(5));
        Assert.Equal(1, outbox.RetryCount);
        Assert.Equal(OutboxMessageStatus.Failed, outbox.Status);
        outbox.MarkProcessed(Now.AddSeconds(15));
        Assert.Equal(OutboxMessageStatus.Processed, outbox.Status);
        Assert.Null(outbox.Error);

        var challenge = MfaChallenge.Create(admin.Id, "chal_hash", Now, Now.AddMinutes(5), "127.0.0.1");
        Assert.True(challenge.IsUsable(Now.AddMinutes(1), maxAttempts: 2));
        challenge.RecordFailedAttempt(Now.AddMinutes(1), maxAttempts: 2);
        Assert.True(challenge.IsUsable(Now.AddMinutes(1), maxAttempts: 2));
        challenge.RecordFailedAttempt(Now.AddMinutes(2), maxAttempts: 2);
        Assert.False(challenge.IsUsable(Now.AddMinutes(2), maxAttempts: 2));

        var rec = AdminRecoveryCode.Create(admin.Id, "rec_hash", Now);
        Assert.True(rec.IsActive);
        rec.MarkUsed(Now.AddMinutes(1));
        Assert.False(rec.IsActive);

        var emailRec = EmailDeliveryRecord.Create("ops@gateway.test", "PasswordReset", "Subject", "SendGrid", Now);
        emailRec.MarkSent("sg_123", 2, Now.AddSeconds(2));
        Assert.Equal("Sent", emailRec.Status);
        Assert.Equal(2, emailRec.AttemptCount);
    }
}

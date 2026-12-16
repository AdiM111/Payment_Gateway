using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class PaymentValidatorTests
{
    [Fact]
    public void CreatePaymentRequestValidator_WithValidRequest_ShouldPass()
    {
        var validator = new CreatePaymentRequestValidator();
        var result = validator.Validate(new CreatePaymentRequest(
            Amount: 2500,
            Currency: "USD",
            MerchantReference: "ORDER-100",
            Description: "Test checkout",
            ReturnUrl: "https://merchant.example.com/callback",
            Metadata: new Dictionary<string, string> { ["orderId"] = "100" }));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void CreatePaymentRequestValidator_WithNonPositiveAmount_ShouldFail(long amount)
    {
        var validator = new CreatePaymentRequestValidator();
        var result = validator.Validate(new CreatePaymentRequest(amount, "USD"));

        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ZZZ")]
    [InlineData("US")]
    public void CreatePaymentRequestValidator_WithInvalidCurrency_ShouldFail(string currency)
    {
        var validator = new CreatePaymentRequestValidator();
        var result = validator.Validate(new CreatePaymentRequest(1000, currency));

        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("pan")]
    [InlineData("cardNumber")]
    [InlineData("cvv")]
    public void CreatePaymentRequestValidator_WithForbiddenCardMetadataKey_ShouldFail(string key)
    {
        var validator = new CreatePaymentRequestValidator();
        var result = validator.Validate(new CreatePaymentRequest(
            1000,
            "USD",
            Metadata: new Dictionary<string, string> { [key] = "secret" }));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void CapturePaymentRequestValidator_WithZeroAmount_ShouldFail()
    {
        var validator = new CapturePaymentRequestValidator();
        var result = validator.Validate(new CapturePaymentRequest(0));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void ListPaymentsQueryValidator_WithInvalidDateRangeOrStatus_ShouldFail()
    {
        var validator = new ListPaymentsQueryValidator();

        var invalidStatus = validator.Validate(new ListPaymentsQuery(Status: "NonExistentStatus"));
        Assert.False(invalidStatus.IsValid);

        var invalidRange = validator.Validate(new ListPaymentsQuery(
            FromUtc: DateTimeOffset.UtcNow,
            ToUtc: DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.False(invalidRange.IsValid);
    }
}

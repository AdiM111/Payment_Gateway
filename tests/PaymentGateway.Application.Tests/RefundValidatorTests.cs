using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class RefundValidatorTests
{
    [Fact]
    public void CreateRefundRequestValidator_WithValidPartialOrFullRequest_ShouldPass()
    {
        var validator = new CreateRefundRequestValidator();

        Assert.True(validator.Validate(new CreateRefundRequest(Amount: 1500, Reason: "Customer return")).IsValid);
        Assert.True(validator.Validate(new CreateRefundRequest(Amount: null, Reason: "Full refund")).IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public void CreateRefundRequestValidator_WithNonPositiveAmount_ShouldFail(long amount)
    {
        var validator = new CreateRefundRequestValidator();
        Assert.False(validator.Validate(new CreateRefundRequest(Amount: amount)).IsValid);
    }

    [Theory]
    [InlineData("pan")]
    [InlineData("cvv")]
    [InlineData("cardNumber")]
    public void CreateRefundRequestValidator_WithForbiddenCardMetadata_ShouldFail(string key)
    {
        var validator = new CreateRefundRequestValidator();
        var result = validator.Validate(new CreateRefundRequest(
            Amount: 500,
            Metadata: new Dictionary<string, string> { [key] = "forbidden" }));

        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(25, true)]
    [InlineData(101, false)]
    public void ListRefundsQueryValidator_ShouldEnforcePageSizeLimits(int pageSize, bool expectedValid)
    {
        var validator = new ListRefundsQueryValidator();
        Assert.Equal(expectedValid, validator.Validate(new ListRefundsQuery(pageSize)).IsValid);
    }
}

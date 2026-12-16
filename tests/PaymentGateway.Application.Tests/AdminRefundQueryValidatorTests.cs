using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class AdminRefundQueryValidatorTests
{
    private readonly AdminListRefundsQueryValidator _validator = new();

    [Fact]
    public void AdminListRefundsQueryValidator_ShouldRejectInvalidFilters()
    {
        Assert.False(_validator.Validate(new AdminListRefundsQuery(PageSize: 0)).IsValid);
        Assert.False(_validator.Validate(new AdminListRefundsQuery(PageSize: 101)).IsValid);
        Assert.False(_validator.Validate(new AdminListRefundsQuery(Status: "BogusStatus")).IsValid);
        Assert.False(_validator.Validate(new AdminListRefundsQuery(
            FromUtc: DateTimeOffset.UtcNow,
            ToUtc: DateTimeOffset.UtcNow.AddMinutes(-5))).IsValid);
        Assert.False(_validator.Validate(new AdminListRefundsQuery(SortBy: "secret")).IsValid);
        Assert.False(_validator.Validate(new AdminListRefundsQuery(SortDirection: "sideways")).IsValid);
    }

    [Fact]
    public void AdminListRefundsQueryValidator_ShouldAcceptValidFilters()
    {
        var result = _validator.Validate(new AdminListRefundsQuery(
            PageSize: 25,
            Search: "ref_123",
            Status: "Succeeded",
            FromUtc: DateTimeOffset.UtcNow.AddDays(-7),
            ToUtc: DateTimeOffset.UtcNow,
            SortBy: "amount",
            SortDirection: "desc"));

        Assert.True(result.IsValid);
    }
}

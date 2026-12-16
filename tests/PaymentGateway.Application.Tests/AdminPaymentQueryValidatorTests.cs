using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class AdminPaymentQueryValidatorTests
{
    private readonly AdminListPaymentsQueryValidator _paymentsValidator = new();
    private readonly AdminListTransactionsQueryValidator _transactionsValidator = new();

    [Fact]
    public void PaymentsQueryValidator_ShouldRejectInvalidRangesAndSortFields()
    {
        var invalidPageSize = _paymentsValidator.Validate(new AdminListPaymentsQuery(PageSize: 101));
        Assert.False(invalidPageSize.IsValid);

        var invalidAmounts = _paymentsValidator.Validate(new AdminListPaymentsQuery(
            MinAmountMinorUnits: 5000,
            MaxAmountMinorUnits: 1000));
        Assert.False(invalidAmounts.IsValid);

        var invalidDates = _paymentsValidator.Validate(new AdminListPaymentsQuery(
            FromUtc: DateTimeOffset.UtcNow,
            ToUtc: DateTimeOffset.UtcNow.AddDays(-1)));
        Assert.False(invalidDates.IsValid);

        var invalidSort = _paymentsValidator.Validate(new AdminListPaymentsQuery(SortBy: "secretField"));
        Assert.False(invalidSort.IsValid);
    }

    [Fact]
    public void PaymentsQueryValidator_ShouldAcceptValidFilters()
    {
        var valid = _paymentsValidator.Validate(new AdminListPaymentsQuery(
            PageSize: 25,
            Search: "pay_123",
            Status: "Captured",
            Currency: "USD",
            MinAmountMinorUnits: 100,
            MaxAmountMinorUnits: 5000,
            FromUtc: DateTimeOffset.UtcNow.AddDays(-7),
            ToUtc: DateTimeOffset.UtcNow,
            SortBy: "amount",
            SortDirection: "desc"));

        Assert.True(valid.IsValid);
    }

    [Fact]
    public void TransactionsQueryValidator_ShouldRejectInvalidEnumsAndRanges()
    {
        Assert.False(_transactionsValidator.Validate(new AdminListTransactionsQuery(Operation: "HackOp")).IsValid);
        Assert.False(_transactionsValidator.Validate(new AdminListTransactionsQuery(Status: "UnknownEnum")).IsValid);
        Assert.False(_transactionsValidator.Validate(new AdminListTransactionsQuery(MinAmountMinorUnits: -1)).IsValid);
        Assert.True(_transactionsValidator.Validate(new AdminListTransactionsQuery(
            Operation: "Capture",
            Status: "Succeeded",
            SortDirection: "asc")).IsValid);
    }
}

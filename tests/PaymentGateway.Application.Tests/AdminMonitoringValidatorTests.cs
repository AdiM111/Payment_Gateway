using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class AdminMonitoringValidatorTests
{
    [Fact]
    public void AdminListAuditLogsQueryValidator_ShouldValidateActorTypeSortAndDates()
    {
        var validator = new AdminListAuditLogsQueryValidator();
        var now = DateTimeOffset.UtcNow;

        Assert.True(validator.Validate(new AdminListAuditLogsQuery(
            PageSize: 25,
            ActorType: "Admin",
            FromUtc: now.AddHours(-1),
            ToUtc: now,
            SortDirection: "desc")).IsValid);

        Assert.False(validator.Validate(new AdminListAuditLogsQuery(PageSize: 0)).IsValid);
        Assert.False(validator.Validate(new AdminListAuditLogsQuery(ActorType: "SuperUser")).IsValid);
        Assert.False(validator.Validate(new AdminListAuditLogsQuery(FromUtc: now, ToUtc: now.AddMinutes(-5))).IsValid);
        Assert.False(validator.Validate(new AdminListAuditLogsQuery(SortDirection: "random")).IsValid);
    }

    [Fact]
    public void AdminListOutboxQueryValidator_ShouldValidateStatusAndDateRange()
    {
        var validator = new AdminListOutboxQueryValidator();
        var now = DateTimeOffset.UtcNow;

        Assert.True(validator.Validate(new AdminListOutboxQuery(
            PageSize: 20,
            Status: "Failed",
            FromUtc: now.AddHours(-2),
            ToUtc: now,
            SortDirection: "asc")).IsValid);

        Assert.False(validator.Validate(new AdminListOutboxQuery(Status: "DeadLettered")).IsValid);
        Assert.False(validator.Validate(new AdminListOutboxQuery(FromUtc: now, ToUtc: now.AddSeconds(-1))).IsValid);
    }

    [Fact]
    public void AdminListReconciliationQueryValidator_ShouldValidateResultAndDateRange()
    {
        var validator = new AdminListReconciliationQueryValidator();

        Assert.True(validator.Validate(new AdminListReconciliationQuery(Result: "Mismatch")).IsValid);
        Assert.False(validator.Validate(new AdminListReconciliationQuery(Result: "ResolvedManually")).IsValid);
    }
}

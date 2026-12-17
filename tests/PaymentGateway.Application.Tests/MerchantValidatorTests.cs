using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class MerchantValidatorTests
{
    [Fact]
    public void CreateMerchantRequestValidator_WithValidRequest_ShouldPass()
    {
        var validator = new CreateMerchantRequestValidator();
        var result = validator.Validate(new CreateMerchantRequest("Acme Payments", ["USD", "EUR"], "mock"));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void CreateMerchantRequestValidator_WithUnsupportedCurrency_ShouldFail()
    {
        var validator = new CreateMerchantRequestValidator();
        var result = validator.Validate(new CreateMerchantRequest("Acme", ["ZZZ"]));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void CreateApiCredentialRequestValidator_WithInvalidScope_ShouldFail()
    {
        var validator = new CreateApiCredentialRequestValidator();
        var result = validator.Validate(new CreateApiCredentialRequest(
            "Primary Key",
            ["admin:all"],
            DateTimeOffset.UtcNow.AddDays(30)));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void CreateApiCredentialRequestValidator_WithPastExpiry_ShouldFail()
    {
        var validator = new CreateApiCredentialRequestValidator();
        var result = validator.Validate(new CreateApiCredentialRequest(
            "Primary Key",
            [GatewayScopes.PaymentsRead],
            DateTimeOffset.UtcNow.AddMinutes(-5)));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void CreateApiCredentialRequestValidator_WithValidScopes_ShouldPass()
    {
        var validator = new CreateApiCredentialRequestValidator();
        var result = validator.Validate(new CreateApiCredentialRequest(
            "Backend Key",
            [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite],
            DateTimeOffset.UtcNow.AddDays(90),
            "Live"));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void CreateApiCredentialRequestValidator_WithInvalidEnvironment_ShouldFail(string environment)
    {
        var validator = new CreateApiCredentialRequestValidator();
        var result = validator.Validate(new CreateApiCredentialRequest(
            "Backend Key",
            [GatewayScopes.PaymentsRead],
            DateTimeOffset.UtcNow.AddDays(30),
            environment));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void RotateApiCredentialRequestValidator_WithInvalidEnvironment_ShouldFail()
    {
        var validator = new RotateApiCredentialRequestValidator();
        var result = validator.Validate(new RotateApiCredentialRequest(Environment: "Sandbox"));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void AdminListApiCredentialsQueryValidator_ShouldValidateFiltersAndPageSize()
    {
        var validator = new AdminListApiCredentialsQueryValidator();

        Assert.True(validator.Validate(new AdminListApiCredentialsQuery(25, null, "acme", "mrc_1", "Live", "Active", "desc")).IsValid);
        Assert.False(validator.Validate(new AdminListApiCredentialsQuery(0)).IsValid);
        Assert.False(validator.Validate(new AdminListApiCredentialsQuery(25, Environment: "Staging")).IsValid);
        Assert.False(validator.Validate(new AdminListApiCredentialsQuery(25, Status: "Deleted")).IsValid);
        Assert.False(validator.Validate(new AdminListApiCredentialsQuery(25, SortDirection: "up")).IsValid);
    }

    [Fact]
    public void CreateAndUpdateMerchantValidators_ShouldValidateBusinessProfileFields()
    {
        var createValidator = new CreateMerchantRequestValidator();
        var updateValidator = new UpdateMerchantRequestValidator();

        var validCreate = new CreateMerchantRequest(
            "Acme Global",
            ["USD", "EUR"],
            "mock",
            100_000,
            ["checkout.acme.com"],
            "Jane Doe",
            "ops@acme.com",
            "+1 555-010-9900",
            "100 Market St, San Francisco, CA",
            "E-Commerce");

        Assert.True(createValidator.Validate(validCreate).IsValid);

        var invalidEmail = validCreate with { Email = "not-an-email" };
        Assert.False(createValidator.Validate(invalidEmail).IsValid);

        var invalidPhone = validCreate with { Phone = "bad-phone-abc!" };
        Assert.False(createValidator.Validate(invalidPhone).IsValid);

        var invalidUpdate = new UpdateMerchantRequest(
            "Acme Global",
            ["USD"],
            Email: "invalid@",
            MaxPaymentAmountMinorUnits: 0);
        Assert.False(updateValidator.Validate(invalidUpdate).IsValid);
    }

    [Fact]
    public void AdminListMerchantsAndSummaryValidators_ShouldEnforceAllowlistsAndUtcRanges()
    {
        var listValidator = new AdminListMerchantsQueryValidator();
        var summaryValidator = new AdminMerchantPaymentSummaryQueryValidator();
        var validCursor = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("off|20"));
        var now = DateTimeOffset.UtcNow;

        Assert.True(listValidator.Validate(new AdminListMerchantsQuery(
            25,
            validCursor,
            "acme",
            "Active",
            now.AddDays(-7),
            now,
            "UpdatedAtUtc",
            "asc")).IsValid);

        Assert.False(listValidator.Validate(new AdminListMerchantsQuery(PageSize: 0)).IsValid);
        Assert.False(listValidator.Validate(new AdminListMerchantsQuery(Status: "UnknownStatus")).IsValid);
        Assert.False(listValidator.Validate(new AdminListMerchantsQuery(SortBy: "PasswordHash")).IsValid);
        Assert.False(listValidator.Validate(new AdminListMerchantsQuery(SortDirection: "sideways")).IsValid);
        Assert.False(listValidator.Validate(new AdminListMerchantsQuery(Cursor: "not-a-valid-cursor!")).IsValid);
        Assert.False(listValidator.Validate(new AdminListMerchantsQuery(
            FromUtc: now,
            ToUtc: now.AddMinutes(-1))).IsValid);

        Assert.True(summaryValidator.Validate(new AdminMerchantPaymentSummaryQuery(
            "mrc_123",
            now.AddDays(-1),
            now)).IsValid);
        Assert.False(summaryValidator.Validate(new AdminMerchantPaymentSummaryQuery("")).IsValid);
        Assert.False(summaryValidator.Validate(new AdminMerchantPaymentSummaryQuery(
            "mrc_123",
            now,
            now.AddDays(-1))).IsValid);
    }
}

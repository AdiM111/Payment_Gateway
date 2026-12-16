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
}

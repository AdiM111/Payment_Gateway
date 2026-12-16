using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class AuthValidatorTests
{
    [Fact]
    public void LoginRequestValidator_ShouldValidateEmailAndPassword()
    {
        var validator = new LoginRequestValidator();
        Assert.True(validator.Validate(new LoginRequest("admin@gateway.test", "StrongPass!123")).IsValid);
        Assert.False(validator.Validate(new LoginRequest("not-an-email", "StrongPass!123")).IsValid);
        Assert.False(validator.Validate(new LoginRequest("admin@gateway.test", "")).IsValid);
    }

    [Theory]
    [InlineData("short1!A")]
    [InlineData("alllowercase123!")]
    [InlineData("ALLUPPERCASE123!")]
    [InlineData("NoDigitsHere!!")]
    [InlineData("NoSymbolsHere123")]
    public void ChangePasswordRequestValidator_ShouldRejectWeakPasswords(string weakPassword)
    {
        var validator = new ChangePasswordRequestValidator();
        var result = validator.Validate(new ChangePasswordRequest("OldStrong!1234", weakPassword));
        Assert.False(result.IsValid);
    }

    [Fact]
    public void ChangePasswordRequestValidator_ShouldRejectSamePasswordReuse()
    {
        var validator = new ChangePasswordRequestValidator();
        var result = validator.Validate(new ChangePasswordRequest("ValidStrong!123", "ValidStrong!123"));
        Assert.False(result.IsValid);
    }

    [Fact]
    public void CreateAdminUserRequestValidator_ShouldValidateRoleAndPolicy()
    {
        var validator = new CreateAdminUserRequestValidator();
        Assert.True(validator.Validate(new CreateAdminUserRequest(
            "Ops Lead",
            "ops@gateway.test",
            "VeryStrong!Pass99",
            "Admin")).IsValid);

        Assert.False(validator.Validate(new CreateAdminUserRequest(
            "Ops Lead",
            "ops@gateway.test",
            "VeryStrong!Pass99",
            "RootGod")).IsValid);
    }
}

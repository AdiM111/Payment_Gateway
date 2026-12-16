using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using PaymentGateway.Application;
using PaymentGateway.Application.Behaviors;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class ApplicationFoundationTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(25, true)]
    [InlineData(100, true)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(101, false)]
    public void PageRequestValidator_ShouldEnforceAllowedPageSizeRange(int pageSize, bool expectedValid)
    {
        var validator = new PageRequestValidator();
        var result = validator.Validate(new PageRequest(pageSize));

        Assert.Equal(expectedValid, result.IsValid);
    }

    [Fact]
    public async Task ValidationBehavior_WhenValidationFails_ShouldThrowAndNotInvokeNext()
    {
        var validators = new IValidator<PageRequest>[] { new PageRequestValidator() };
        var behavior = new ValidationBehavior<PageRequest, string>(validators);
        var nextCalled = false;

        await Assert.ThrowsAsync<ValidationException>(() =>
            behavior.Handle(
                new PageRequest(PageSize: 500),
                _ =>
                {
                    nextCalled = true;
                    return Task.FromResult("ok");
                },
                CancellationToken.None));

        Assert.False(nextCalled);
    }

    [Fact]
    public async Task ValidationBehavior_WhenValid_ShouldInvokeNext()
    {
        var validators = new IValidator<PageRequest>[] { new PageRequestValidator() };
        var behavior = new ValidationBehavior<PageRequest, string>(validators);

        var response = await behavior.Handle(
            new PageRequest(PageSize: 20),
            _ => Task.FromResult("ok"),
            CancellationToken.None);

        Assert.Equal("ok", response);
    }

    [Fact]
    public void AddApplication_ShouldRegisterValidatorsAndPipelineBehavior()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetService<IValidator<PageRequest>>());
        Assert.NotEmpty(provider.GetServices<IPipelineBehavior<PageRequest, string>>());
    }
}

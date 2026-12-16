using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Application.Validators;

public sealed class CreateMerchantRequestValidator : AbstractValidator<CreateMerchantRequest>
{
    public CreateMerchantRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Merchant name is required.")
            .MaximumLength(200).WithMessage("Merchant name must not exceed 200 characters.");

        RuleFor(x => x.AllowedCurrencies)
            .NotEmpty().WithMessage("At least one ISO 4217 currency is required.");

        RuleForEach(x => x.AllowedCurrencies)
            .Must(Currency.IsSupported)
            .WithMessage("'{PropertyValue}' is not a supported ISO 4217 currency code.");

        RuleFor(x => x.DefaultProvider)
            .MaximumLength(64)
            .When(x => x.DefaultProvider is not null);
    }
}

public sealed class UpdateMerchantRequestValidator : AbstractValidator<UpdateMerchantRequest>
{
    public UpdateMerchantRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Merchant name is required.")
            .MaximumLength(200).WithMessage("Merchant name must not exceed 200 characters.");

        RuleFor(x => x.AllowedCurrencies)
            .NotEmpty().WithMessage("At least one ISO 4217 currency is required.");

        RuleForEach(x => x.AllowedCurrencies)
            .Must(Currency.IsSupported)
            .WithMessage("'{PropertyValue}' is not a supported ISO 4217 currency code.");

        RuleFor(x => x.DefaultProvider)
            .MaximumLength(64)
            .When(x => x.DefaultProvider is not null);
    }
}

public sealed class CreateApiCredentialRequestValidator : AbstractValidator<CreateApiCredentialRequest>
{
    public CreateApiCredentialRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Credential name is required.")
            .MaximumLength(150).WithMessage("Credential name must not exceed 150 characters.");

        RuleFor(x => x.Scopes)
            .NotEmpty().WithMessage("At least one authorization scope is required.");

        RuleForEach(x => x.Scopes)
            .Must(GatewayScopes.IsValid)
            .WithMessage("'{PropertyValue}' is not a valid gateway scope.");

        RuleFor(x => x.ExpiresAtUtc)
            .GreaterThan(_ => DateTimeOffset.UtcNow)
            .When(x => x.ExpiresAtUtc.HasValue)
            .WithMessage("Credential expiry must be in the future.");

        RuleFor(x => x.Environment)
            .Must(e => !string.IsNullOrWhiteSpace(e) &&
                (e.Trim().Equals("test", StringComparison.OrdinalIgnoreCase) ||
                 e.Trim().Equals("live", StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Environment))
            .WithMessage("Environment must be 'Test' or 'Live'.");
    }
}

public sealed class RotateApiCredentialRequestValidator : AbstractValidator<RotateApiCredentialRequest>
{
    public RotateApiCredentialRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(150)
            .When(x => x.Name is not null);

        RuleFor(x => x.Scopes)
            .NotEmpty()
            .When(x => x.Scopes is not null);

        RuleForEach(x => x.Scopes!)
            .Must(GatewayScopes.IsValid)
            .When(x => x.Scopes is not null)
            .WithMessage("'{PropertyValue}' is not a valid gateway scope.");

        RuleFor(x => x.ExpiresAtUtc)
            .GreaterThan(_ => DateTimeOffset.UtcNow)
            .When(x => x.ExpiresAtUtc.HasValue)
            .WithMessage("Credential expiry must be in the future.");

        RuleFor(x => x.Environment)
            .Must(e => !string.IsNullOrWhiteSpace(e) &&
                (e.Trim().Equals("test", StringComparison.OrdinalIgnoreCase) ||
                 e.Trim().Equals("live", StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Environment))
            .WithMessage("Environment must be 'Test' or 'Live'.");
    }
}

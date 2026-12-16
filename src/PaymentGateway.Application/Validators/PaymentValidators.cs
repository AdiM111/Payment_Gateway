using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Application.Validators;

public sealed class CreatePaymentRequestValidator : AbstractValidator<CreatePaymentRequest>
{
    private static readonly HashSet<string> ForbiddenCardFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "pan",
        "card",
        "cardnumber",
        "card_number",
        "cvv",
        "cvc",
        "cvv2",
        "cid",
        "expiry",
        "trackdata"
    };

    public CreatePaymentRequestValidator()
    {
        RuleFor(x => x.Amount)
            .GreaterThan(0)
            .WithMessage("Amount must be greater than zero minor units.");

        RuleFor(x => x.Currency)
            .NotEmpty().WithMessage("Currency is required.")
            .Must(Currency.IsSupported)
            .WithMessage("'{PropertyValue}' is not a supported ISO 4217 currency code.");

        RuleFor(x => x.MerchantReference)
            .MaximumLength(128)
            .When(x => x.MerchantReference is not null);

        RuleFor(x => x.Description)
            .MaximumLength(500)
            .When(x => x.Description is not null);

        RuleFor(x => x.ReturnUrl)
            .MaximumLength(2048)
            .Must(url => Uri.TryCreate(url, UriKind.Absolute, out _))
            .WithMessage("ReturnUrl must be a valid absolute URI.")
            .When(x => !string.IsNullOrWhiteSpace(x.ReturnUrl));

        RuleFor(x => x.Metadata)
            .Must(meta => meta is null || meta.Count <= 20)
            .WithMessage("Metadata cannot exceed 20 entries.")
            .Must(meta => meta is null || meta.Keys.All(k => !string.IsNullOrWhiteSpace(k) && k.Length <= 64 && !ForbiddenCardFieldNames.Contains(k.Trim())))
            .WithMessage("Metadata contains prohibited raw card or empty keys.")
            .Must(meta => meta is null || meta.Values.All(v => v is null || v.Length <= 512))
            .WithMessage("Metadata values cannot exceed 512 characters.");
    }
}

public sealed class CapturePaymentRequestValidator : AbstractValidator<CapturePaymentRequest>
{
    public CapturePaymentRequestValidator()
    {
        RuleFor(x => x.Amount)
            .GreaterThan(0)
            .When(x => x.Amount.HasValue)
            .WithMessage("Capture amount must be greater than zero minor units when provided.");
    }
}

public sealed class VerifyPaymentRequestValidator : AbstractValidator<VerifyPaymentRequest>
{
    public VerifyPaymentRequestValidator()
    {
        RuleFor(x => x.ProviderOrderId)
            .NotEmpty().WithMessage("ProviderOrderId is required.")
            .MaximumLength(128);

        RuleFor(x => x.ProviderPaymentId)
            .NotEmpty().WithMessage("ProviderPaymentId is required.")
            .MaximumLength(128);

        RuleFor(x => x.ProviderSignature)
            .NotEmpty().WithMessage("ProviderSignature is required.")
            .MaximumLength(256);
    }
}

public sealed class ListPaymentsQueryValidator : AbstractValidator<ListPaymentsQuery>
{
    public ListPaymentsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");

        RuleFor(x => x.Status)
            .Must(s => Enum.TryParse<PaymentStatus>(s, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid payment status filter.");

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");

        RuleFor(x => x.MerchantReference)
            .MaximumLength(128)
            .When(x => x.MerchantReference is not null);
    }
}

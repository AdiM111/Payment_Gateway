using FluentValidation;
using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Validators;

public sealed class CreateRefundRequestValidator : AbstractValidator<CreateRefundRequest>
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

    public CreateRefundRequestValidator()
    {
        RuleFor(x => x.Amount)
            .GreaterThan(0)
            .When(x => x.Amount.HasValue)
            .WithMessage("Refund amount must be greater than zero minor units.");

        RuleFor(x => x.Reason)
            .MaximumLength(500)
            .When(x => x.Reason is not null);

        RuleFor(x => x.MerchantReference)
            .MaximumLength(128)
            .When(x => x.MerchantReference is not null);

        RuleFor(x => x.Metadata)
            .Must(meta => meta is null || meta.Count <= 20)
            .WithMessage("Metadata cannot exceed 20 entries.")
            .Must(meta => meta is null || meta.Keys.All(k => !string.IsNullOrWhiteSpace(k) && k.Length <= 64 && !ForbiddenCardFieldNames.Contains(k.Trim())))
            .WithMessage("Metadata contains prohibited raw card or empty keys.")
            .Must(meta => meta is null || meta.Values.All(v => v is null || v.Length <= 512))
            .WithMessage("Metadata values cannot exceed 512 characters.");
    }
}

public sealed class ListRefundsQueryValidator : AbstractValidator<ListRefundsQuery>
{
    public ListRefundsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");
    }
}

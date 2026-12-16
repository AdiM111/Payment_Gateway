using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Application.Validators;

public sealed class AdminListRefundsQueryValidator : AbstractValidator<AdminListRefundsQuery>
{
    private static readonly HashSet<string> AllowedSortFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "createdAtUtc",
        "amount",
        "status"
    };

    private static readonly HashSet<string> AllowedDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        "asc",
        "desc"
    };

    public AdminListRefundsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");

        RuleFor(x => x.Search)
            .MaximumLength(128)
            .When(x => x.Search is not null);

        RuleFor(x => x.Status)
            .Must(s => !string.IsNullOrWhiteSpace(s) && Enum.TryParse<RefundStatus>(s, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid refund status filter.");

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");

        RuleFor(x => x.SortBy)
            .Must(s => !string.IsNullOrWhiteSpace(s) && AllowedSortFields.Contains(s))
            .When(x => !string.IsNullOrWhiteSpace(x.SortBy))
            .WithMessage("SortBy must be createdAtUtc, amount, or status.");

        RuleFor(x => x.SortDirection)
            .Must(s => !string.IsNullOrWhiteSpace(s) && AllowedDirections.Contains(s))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be asc or desc.");
    }
}

using FluentValidation;
using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Validators;

/// <summary>
/// Validates standard pagination query parameters against safe API limits.
/// </summary>
public sealed class PageRequestValidator : AbstractValidator<PageRequest>
{
    public const int MaxPageSize = 100;

    public PageRequestValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {MaxPageSize}.");

        RuleFor(x => x.Cursor)
            .MaximumLength(256)
            .When(x => x.Cursor is not null);
    }
}

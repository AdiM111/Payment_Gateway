using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Application.Validators;

/// <summary>
/// Validates UTC date ranges and optional ISO 4217 currency filters for Admin dashboard queries.
/// </summary>
public sealed class AdminDashboardQueryValidator : AbstractValidator<AdminDashboardQuery>
{
    public const int MaxRangeDays = 366;

    public AdminDashboardQueryValidator()
    {
        RuleFor(x => x)
            .Must(x => !x.FromUtc.HasValue || !x.ToUtc.HasValue || x.FromUtc.Value <= x.ToUtc.Value)
            .WithMessage("fromUtc must be earlier than or equal to toUtc.");

        RuleFor(x => x)
            .Must(x => !x.FromUtc.HasValue || !x.ToUtc.HasValue ||
                       (x.ToUtc.Value.UtcDateTime - x.FromUtc.Value.UtcDateTime).TotalDays <= MaxRangeDays)
            .WithMessage($"Date range cannot exceed {MaxRangeDays} days.");

        RuleFor(x => x.Currency)
            .Must(currency => string.IsNullOrWhiteSpace(currency) || Currency.IsSupported(currency))
            .WithMessage("Currency must be a supported 3-letter ISO 4217 currency code.");
    }
}

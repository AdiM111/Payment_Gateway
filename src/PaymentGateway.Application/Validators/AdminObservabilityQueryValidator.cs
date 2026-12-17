using FluentValidation;
using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Validators;

/// <summary>
/// Validates filters and UTC bounds for Admin application log queries.
/// </summary>
public sealed class AdminObservabilityQueryValidator : AbstractValidator<AdminListApplicationLogsQuery>
{
    private static readonly HashSet<string> AllowedLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Trace", "Debug", "Information", "Warning", "Error", "Critical", "Fatal"
    };

    public AdminObservabilityQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize);

        RuleFor(x => x.Level)
            .Must(l => string.IsNullOrWhiteSpace(l) || AllowedLevels.Contains(l.Trim()))
            .WithMessage("Level must be one of: Trace, Debug, Information, Warning, Error, Critical.");

        RuleFor(x => x)
            .Must(x => !x.FromUtc.HasValue || !x.ToUtc.HasValue || x.FromUtc.Value <= x.ToUtc.Value)
            .WithMessage("fromUtc must be earlier than or equal to toUtc.");
    }
}

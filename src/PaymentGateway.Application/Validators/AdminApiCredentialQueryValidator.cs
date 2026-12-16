using FluentValidation;
using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Validators;

public sealed class AdminListApiCredentialsQueryValidator : AbstractValidator<AdminListApiCredentialsQuery>
{
    private static readonly string[] AllowedEnvironments = ["Test", "Live"];
    private static readonly string[] AllowedStatuses = ["Active", "Revoked", "Expired"];
    private static readonly string[] AllowedSortDirections = ["asc", "desc"];

    public AdminListApiCredentialsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");

        RuleFor(x => x.Search)
            .MaximumLength(150)
            .When(x => x.Search is not null);

        RuleFor(x => x.MerchantPublicId)
            .MaximumLength(40)
            .When(x => x.MerchantPublicId is not null);

        RuleFor(x => x.Environment)
            .Must(e => !string.IsNullOrWhiteSpace(e) &&
                AllowedEnvironments.Any(a => a.Equals(e.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Environment))
            .WithMessage("Environment filter must be 'Test' or 'Live'.");

        RuleFor(x => x.Status)
            .Must(s => !string.IsNullOrWhiteSpace(s) &&
                AllowedStatuses.Any(a => a.Equals(s.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Status filter must be 'Active', 'Revoked', or 'Expired'.");

        RuleFor(x => x.SortDirection)
            .Must(d => !string.IsNullOrWhiteSpace(d) &&
                AllowedSortDirections.Any(a => a.Equals(d.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be 'asc' or 'desc'.");
    }
}

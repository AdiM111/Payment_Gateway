using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Application.Validators;

public sealed class AdminListPaymentsQueryValidator : AbstractValidator<AdminListPaymentsQuery>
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

    public AdminListPaymentsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");

        RuleFor(x => x.Search)
            .MaximumLength(128)
            .When(x => x.Search is not null);

        RuleFor(x => x.Status)
            .Must(s => Enum.TryParse<PaymentStatus>(s, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid payment status filter.");

        RuleFor(x => x.Currency)
            .Must(c => !string.IsNullOrWhiteSpace(c) && Currency.IsSupported(c))
            .When(x => !string.IsNullOrWhiteSpace(x.Currency))
            .WithMessage("'{PropertyValue}' is not a supported ISO 4217 currency code.");

        RuleFor(x => x.MinAmountMinorUnits)
            .GreaterThanOrEqualTo(0)
            .When(x => x.MinAmountMinorUnits.HasValue)
            .WithMessage("Minimum amount cannot be negative.");

        RuleFor(x => x.MaxAmountMinorUnits)
            .GreaterThanOrEqualTo(x => x.MinAmountMinorUnits!.Value)
            .When(x => x.MinAmountMinorUnits.HasValue && x.MaxAmountMinorUnits.HasValue)
            .WithMessage("MaxAmountMinorUnits must be greater than or equal to MinAmountMinorUnits.");

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");

        RuleFor(x => x.SortBy)
            .Must(s => AllowedSortFields.Contains(s!))
            .When(x => !string.IsNullOrWhiteSpace(x.SortBy))
            .WithMessage("SortBy must be createdAtUtc, amount, or status.");

        RuleFor(x => x.SortDirection)
            .Must(s => AllowedDirections.Contains(s!))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be asc or desc.");
    }
}

public sealed class AdminListTransactionsQueryValidator : AbstractValidator<AdminListTransactionsQuery>
{
    private static readonly HashSet<string> AllowedDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        "asc",
        "desc"
    };

    public AdminListTransactionsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");

        RuleFor(x => x.Search)
            .MaximumLength(128)
            .When(x => x.Search is not null);

        RuleFor(x => x.Status)
            .Must(s => Enum.TryParse<PaymentAttemptStatus>(s, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid transaction status filter.");

        RuleFor(x => x.Operation)
            .Must(o => Enum.TryParse<PaymentOperationType>(o, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Operation))
            .WithMessage("Invalid transaction operation filter.");

        RuleFor(x => x.MinAmountMinorUnits)
            .GreaterThanOrEqualTo(0)
            .When(x => x.MinAmountMinorUnits.HasValue)
            .WithMessage("Minimum amount cannot be negative.");

        RuleFor(x => x.MaxAmountMinorUnits)
            .GreaterThanOrEqualTo(x => x.MinAmountMinorUnits!.Value)
            .When(x => x.MinAmountMinorUnits.HasValue && x.MaxAmountMinorUnits.HasValue)
            .WithMessage("MaxAmountMinorUnits must be greater than or equal to MinAmountMinorUnits.");

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");

        RuleFor(x => x.SortDirection)
            .Must(s => AllowedDirections.Contains(s!))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be asc or desc.");
    }
}

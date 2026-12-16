using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Application.Validators;

public sealed class AdminListAuditLogsQueryValidator : AbstractValidator<AdminListAuditLogsQuery>
{
    private static readonly string[] AllowedActorTypes =
        ["Admin", "Merchant", "Worker", "ProviderWebhook", "System"];

    private static readonly string[] AllowedSortDirections = ["asc", "desc"];

    public AdminListAuditLogsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize);

        RuleFor(x => x.ActorType)
            .Must(v => !string.IsNullOrWhiteSpace(v) &&
                AllowedActorTypes.Any(a => a.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.ActorType))
            .WithMessage("ActorType must be Admin, Merchant, Worker, ProviderWebhook, or System.");

        RuleFor(x => x.SortDirection)
            .Must(d => !string.IsNullOrWhiteSpace(d) &&
                AllowedSortDirections.Any(a => a.Equals(d.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be 'asc' or 'desc'.");

        RuleFor(x => x)
            .Must(q => !q.FromUtc.HasValue || !q.ToUtc.HasValue || q.FromUtc.Value <= q.ToUtc.Value)
            .WithMessage("FromUtc must be earlier than or equal to ToUtc.");
    }
}

public sealed class AdminListOutboxQueryValidator : AbstractValidator<AdminListOutboxQuery>
{
    private static readonly string[] AllowedSortDirections = ["asc", "desc"];

    public AdminListOutboxQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize);

        RuleFor(x => x.Status)
            .Must(s => !string.IsNullOrWhiteSpace(s) && Enum.TryParse<OutboxMessageStatus>(s.Trim(), ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Outbox status filter must be Pending, Processing, Processed, or Failed.");

        RuleFor(x => x.SortDirection)
            .Must(d => !string.IsNullOrWhiteSpace(d) &&
                AllowedSortDirections.Any(a => a.Equals(d.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be 'asc' or 'desc'.");

        RuleFor(x => x)
            .Must(q => !q.FromUtc.HasValue || !q.ToUtc.HasValue || q.FromUtc.Value <= q.ToUtc.Value)
            .WithMessage("FromUtc must be earlier than or equal to ToUtc.");
    }
}

public sealed class AdminListReconciliationQueryValidator : AbstractValidator<AdminListReconciliationQuery>
{
    private static readonly string[] AllowedResults = ["Pending", "Mismatch", "Reconciled", "Failed"];
    private static readonly string[] AllowedSortDirections = ["asc", "desc"];

    public AdminListReconciliationQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize);

        RuleFor(x => x.Result)
            .Must(r => !string.IsNullOrWhiteSpace(r) &&
                AllowedResults.Any(a => a.Equals(r.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Result))
            .WithMessage("Reconciliation result filter must be Pending, Mismatch, Reconciled, or Failed.");

        RuleFor(x => x.SortDirection)
            .Must(d => !string.IsNullOrWhiteSpace(d) &&
                AllowedSortDirections.Any(a => a.Equals(d.Trim(), StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be 'asc' or 'desc'.");

        RuleFor(x => x)
            .Must(q => !q.FromUtc.HasValue || !q.ToUtc.HasValue || q.FromUtc.Value <= q.ToUtc.Value)
            .WithMessage("FromUtc must be earlier than or equal to ToUtc.");
    }
}

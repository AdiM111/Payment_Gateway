using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Application.Validators;

public static class WebhookEventCatalog
{
    public static readonly HashSet<string> SupportedEvents = new(StringComparer.OrdinalIgnoreCase)
    {
        "*",
        "payment.authorized",
        "payment.captured",
        "payment.failed",
        "payment.cancelled",
        "payment.reconciliation_required",
        "refund.succeeded",
        "refund.pending",
        "refund.processing",
        "refund.failed",
        "refund.reconciliation_required"
    };

    public static bool IsAllowed(string? eventType) =>
        !string.IsNullOrWhiteSpace(eventType) && SupportedEvents.Contains(eventType.Trim());
}

public sealed class CreateWebhookEndpointRequestValidator : AbstractValidator<CreateWebhookEndpointRequest>
{
    public CreateWebhookEndpointRequestValidator()
    {
        RuleFor(x => x.Url)
            .NotEmpty().WithMessage("Webhook URL is required.")
            .MaximumLength(2048)
            .Must(url => Uri.TryCreate(url, UriKind.Absolute, out _))
            .WithMessage("Webhook URL must be a valid absolute URI.");

        RuleFor(x => x.SubscribedEvents)
            .NotEmpty().WithMessage("At least one subscribed event type is required.")
            .Must(events => events.Count <= 30)
            .WithMessage("SubscribedEvents cannot exceed 30 entries.");

        RuleForEach(x => x.SubscribedEvents)
            .NotEmpty()
            .MaximumLength(128);
    }
}

public sealed class UpdateWebhookEndpointRequestValidator : AbstractValidator<UpdateWebhookEndpointRequest>
{
    public UpdateWebhookEndpointRequestValidator()
    {
        RuleFor(x => x.Url)
            .NotEmpty().WithMessage("Webhook URL is required.")
            .MaximumLength(2048)
            .Must(url => Uri.TryCreate(url, UriKind.Absolute, out _))
            .WithMessage("Webhook URL must be a valid absolute URI.");

        RuleFor(x => x.SubscribedEvents)
            .NotEmpty().WithMessage("At least one subscribed event type is required.")
            .Must(events => events.Count <= 30)
            .WithMessage("SubscribedEvents cannot exceed 30 entries.");

        RuleForEach(x => x.SubscribedEvents)
            .Must(WebhookEventCatalog.IsAllowed)
            .WithMessage("'{PropertyValue}' is not a supported webhook event type.");
    }
}

public sealed class AdminListWebhookEndpointsQueryValidator : AbstractValidator<AdminListWebhookEndpointsQuery>
{
    public AdminListWebhookEndpointsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize);

        RuleFor(x => x.Search)
            .MaximumLength(128)
            .When(x => x.Search is not null);

        RuleFor(x => x.Status)
            .Must(s => !string.IsNullOrWhiteSpace(s) && Enum.TryParse<WebhookEndpointStatus>(s, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid webhook endpoint status filter.");
    }
}

public sealed class AdminListWebhookDeliveriesQueryValidator : AbstractValidator<AdminListWebhookDeliveriesQuery>
{
    public AdminListWebhookDeliveriesQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize);

        RuleFor(x => x.Search)
            .MaximumLength(128)
            .When(x => x.Search is not null);

        RuleFor(x => x.Status)
            .Must(s => !string.IsNullOrWhiteSpace(s) && Enum.TryParse<WebhookDeliveryStatus>(s, ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid webhook delivery status filter.");

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");
    }
}

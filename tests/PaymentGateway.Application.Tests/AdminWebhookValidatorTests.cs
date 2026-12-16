using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Application.Tests;

public sealed class AdminWebhookValidatorTests
{
    private readonly UpdateWebhookEndpointRequestValidator _updateValidator = new();
    private readonly AdminListWebhookEndpointsQueryValidator _endpointsQueryValidator = new();
    private readonly AdminListWebhookDeliveriesQueryValidator _deliveriesQueryValidator = new();

    [Fact]
    public void UpdateWebhookEndpointValidator_ShouldRejectUnsupportedEventsAndInvalidUrls()
    {
        Assert.False(_updateValidator.Validate(new UpdateWebhookEndpointRequest("not-a-url", ["payment.captured"])).IsValid);
        Assert.False(_updateValidator.Validate(new UpdateWebhookEndpointRequest("https://merchant.example/hook", [])).IsValid);
        Assert.False(_updateValidator.Validate(new UpdateWebhookEndpointRequest("https://merchant.example/hook", ["evil.custom.event"])).IsValid);

        Assert.True(_updateValidator.Validate(new UpdateWebhookEndpointRequest(
            "https://merchant.example/hook",
            ["payment.captured", "refund.succeeded"])).IsValid);
    }

    [Fact]
    public void AdminListQueriesValidator_ShouldEnforceBoundsAndEnums()
    {
        Assert.False(_endpointsQueryValidator.Validate(new AdminListWebhookEndpointsQuery(PageSize: 200)).IsValid);
        Assert.False(_endpointsQueryValidator.Validate(new AdminListWebhookEndpointsQuery(Status: "Bogus")).IsValid);
        Assert.True(_endpointsQueryValidator.Validate(new AdminListWebhookEndpointsQuery(Status: "Active")).IsValid);

        Assert.False(_deliveriesQueryValidator.Validate(new AdminListWebhookDeliveriesQuery(Status: "Fake")).IsValid);
        Assert.False(_deliveriesQueryValidator.Validate(new AdminListWebhookDeliveriesQuery(
            FromUtc: DateTimeOffset.UtcNow,
            ToUtc: DateTimeOffset.UtcNow.AddHours(-1))).IsValid);
        Assert.True(_deliveriesQueryValidator.Validate(new AdminListWebhookDeliveriesQuery(Status: "DeadLettered")).IsValid);
    }
}

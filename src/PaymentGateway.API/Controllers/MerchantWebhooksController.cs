using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Merchant-authenticated management of outbound webhook endpoints, secret rotation, and delivery logs.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/webhooks")]
[Authorize(AuthenticationSchemes = AuthConstants.MerchantScheme)]
public sealed class MerchantWebhooksController : ControllerBase
{
    private readonly IMerchantWebhookService _webhookService;

    public MerchantWebhooksController(IMerchantWebhookService webhookService)
    {
        _webhookService = webhookService;
    }

    [HttpPost("endpoints")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksWrite)]
    [ProducesResponseType(typeof(CreatedMerchantWebhookEndpointDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CreatedMerchantWebhookEndpointDto>> CreateEndpoint(
        [FromBody] CreateWebhookEndpointRequest request,
        CancellationToken cancellationToken)
    {
        var created = await _webhookService.CreateEndpointAsync(request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpGet("endpoints")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksRead)]
    [ProducesResponseType(typeof(IReadOnlyCollection<MerchantWebhookEndpointDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<MerchantWebhookEndpointDto>>> ListEndpoints(
        CancellationToken cancellationToken)
    {
        var endpoints = await _webhookService.ListEndpointsAsync(cancellationToken);
        return Ok(endpoints);
    }

    [HttpPut("endpoints/{endpointId}")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksWrite)]
    [ProducesResponseType(typeof(MerchantWebhookEndpointDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<MerchantWebhookEndpointDto>> UpdateEndpoint(
        string endpointId,
        [FromBody] UpdateWebhookEndpointRequest request,
        CancellationToken cancellationToken)
    {
        return Ok(await _webhookService.UpdateEndpointAsync(endpointId, request, cancellationToken));
    }

    [HttpPost("endpoints/{endpointId}/activate")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksWrite)]
    [ProducesResponseType(typeof(MerchantWebhookEndpointDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantWebhookEndpointDto>> ActivateEndpoint(
        string endpointId,
        CancellationToken cancellationToken)
    {
        return Ok(await _webhookService.ActivateEndpointAsync(endpointId, cancellationToken));
    }

    [HttpPost("endpoints/{endpointId}/deactivate")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksWrite)]
    [ProducesResponseType(typeof(MerchantWebhookEndpointDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantWebhookEndpointDto>> DeactivateEndpoint(
        string endpointId,
        CancellationToken cancellationToken)
    {
        return Ok(await _webhookService.DeactivateEndpointAsync(endpointId, cancellationToken));
    }

    [HttpPost("endpoints/{endpointId}/rotate-secret")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksWrite)]
    [ProducesResponseType(typeof(RotatedWebhookSecretDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RotatedWebhookSecretDto>> RotateSecret(
        string endpointId,
        CancellationToken cancellationToken)
    {
        return Ok(await _webhookService.RotateSecretAsync(endpointId, cancellationToken));
    }

    [HttpGet("deliveries")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksRead)]
    [ProducesResponseType(typeof(PagedResult<WebhookDeliveryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<WebhookDeliveryDto>>> ListDeliveries(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _webhookService.ListDeliveriesAsync(new PageRequest(pageSize, cursor), cancellationToken));
    }

    [HttpPost("deliveries/{deliveryId:guid}/retry")]
    [Authorize(Policy = AuthConstants.Policies.WebhooksWrite)]
    [ProducesResponseType(typeof(RetryWebhookDeliveryResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RetryWebhookDeliveryResultDto>> RetryDelivery(
        Guid deliveryId,
        CancellationToken cancellationToken)
    {
        return Ok(await _webhookService.RetryDeliveryAsync(deliveryId, cancellationToken));
    }
}

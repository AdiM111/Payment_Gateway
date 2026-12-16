using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Privileged administrative endpoints for cross-merchant webhook endpoint management, delivery monitoring, and manual retries.
/// Never exposes signing secrets or raw payload secrets.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/webhooks")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminWebhooksController : ControllerBase
{
    private readonly IAdminWebhookService _adminWebhookService;

    public AdminWebhooksController(IAdminWebhookService adminWebhookService)
    {
        _adminWebhookService = adminWebhookService;
    }

    [HttpGet("endpoints")]
    [ProducesResponseType(typeof(PagedResult<AdminWebhookEndpointSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminWebhookEndpointSummaryDto>>> ListEndpoints(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListWebhookEndpointsQuery(pageSize, cursor, search, merchantId, status, sortDirection);
        return Ok(await _adminWebhookService.ListEndpointsAsync(query, cancellationToken));
    }

    [HttpGet("endpoints/{id}")]
    [ProducesResponseType(typeof(AdminWebhookEndpointDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminWebhookEndpointDetailsDto>> GetEndpointDetails(
        string id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _adminWebhookService.GetEndpointDetailsAsync(id, cancellationToken));
    }

    [HttpPut("endpoints/{id}")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantWebhookEndpointDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<MerchantWebhookEndpointDto>> UpdateEndpoint(
        string id,
        [FromBody] UpdateWebhookEndpointRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        return Ok(await _adminWebhookService.UpdateEndpointAsync(id, request, actor, cancellationToken));
    }

    [HttpPost("endpoints/{id}/activate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantWebhookEndpointDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantWebhookEndpointDto>> ActivateEndpoint(
        string id,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        return Ok(await _adminWebhookService.ActivateEndpointAsync(id, actor, cancellationToken));
    }

    [HttpPost("endpoints/{id}/deactivate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantWebhookEndpointDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantWebhookEndpointDto>> DeactivateEndpoint(
        string id,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        return Ok(await _adminWebhookService.DeactivateEndpointAsync(id, actor, cancellationToken));
    }

    [HttpGet("deliveries")]
    [ProducesResponseType(typeof(PagedResult<AdminWebhookDeliverySummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminWebhookDeliverySummaryDto>>> ListDeliveries(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? eventType = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] string? endpointId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListWebhookDeliveriesQuery(
            pageSize,
            cursor,
            search,
            status,
            eventType,
            merchantId,
            endpointId,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _adminWebhookService.ListDeliveriesAsync(query, cancellationToken));
    }

    [HttpGet("deliveries/{id:guid}")]
    [ProducesResponseType(typeof(AdminWebhookDeliveryDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminWebhookDeliveryDetailsDto>> GetDeliveryDetails(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _adminWebhookService.GetDeliveryDetailsAsync(id, cancellationToken));
    }

    [HttpPost("deliveries/{id:guid}/retry")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSupport)]
    [ProducesResponseType(typeof(RetryWebhookDeliveryResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RetryWebhookDeliveryResultDto>> RetryDelivery(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        return Ok(await _adminWebhookService.RetryDeliveryAsync(id, actor, cancellationToken));
    }
}

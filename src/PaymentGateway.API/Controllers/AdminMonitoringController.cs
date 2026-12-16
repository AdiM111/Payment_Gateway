using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Read-only privileged administrative observability endpoints for Audit Logs, Transactional Outbox,
/// Reconciliation Diagnostics, and Background Worker Health.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminMonitoringController : ControllerBase
{
    private readonly IAdminMonitoringService _monitoringService;

    public AdminMonitoringController(IAdminMonitoringService monitoringService)
    {
        _monitoringService = monitoringService;
    }

    [HttpGet("audit-logs")]
    [ProducesResponseType(typeof(PagedResult<AdminAuditLogSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminAuditLogSummaryDto>>> ListAuditLogs(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? actorType = null,
        [FromQuery] string? action = null,
        [FromQuery] string? resourceType = null,
        [FromQuery] string? outcome = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListAuditLogsQuery(
            pageSize,
            cursor,
            search,
            actorType,
            action,
            resourceType,
            outcome,
            merchantId,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _monitoringService.ListAuditLogsAsync(query, cancellationToken));
    }

    [HttpGet("audit-logs/{id:guid}")]
    [ProducesResponseType(typeof(AdminAuditLogDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminAuditLogDetailsDto>> GetAuditLogDetails(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetAuditLogDetailsAsync(id, cancellationToken));
    }

    [HttpGet("outbox")]
    [ProducesResponseType(typeof(PagedResult<AdminOutboxSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminOutboxSummaryDto>>> ListOutboxMessages(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? eventType = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListOutboxQuery(
            pageSize,
            cursor,
            search,
            status,
            eventType,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _monitoringService.ListOutboxMessagesAsync(query, cancellationToken));
    }

    [HttpGet("outbox/{id:guid}")]
    [ProducesResponseType(typeof(AdminOutboxDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminOutboxDetailsDto>> GetOutboxMessageDetails(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetOutboxMessageDetailsAsync(id, cancellationToken));
    }

    [HttpGet("reconciliation")]
    [ProducesResponseType(typeof(PagedResult<AdminReconciliationSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminReconciliationSummaryDto>>> ListReconciliations(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? provider = null,
        [FromQuery] string? result = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListReconciliationQuery(
            pageSize,
            cursor,
            search,
            provider,
            result,
            merchantId,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _monitoringService.ListReconciliationsAsync(query, cancellationToken));
    }

    [HttpGet("reconciliation/{id}")]
    [ProducesResponseType(typeof(AdminReconciliationDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminReconciliationDetailsDto>> GetReconciliationDetails(
        string id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetReconciliationDetailsAsync(id, cancellationToken));
    }

    [HttpGet("workers/health")]
    [ProducesResponseType(typeof(AdminWorkersHealthResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminWorkersHealthResponseDto>> GetWorkersHealth(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetWorkersHealthAsync(cancellationToken));
    }
}

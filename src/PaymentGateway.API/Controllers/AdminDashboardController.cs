using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Read-only administrative endpoints for cross-merchant dashboard KPI aggregation and UTC time-series analytics.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/dashboard")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminDashboardController : ControllerBase
{
    private readonly IAdminDashboardService _adminDashboardService;

    public AdminDashboardController(IAdminDashboardService adminDashboardService)
    {
        _adminDashboardService = adminDashboardService;
    }

    [HttpGet("summary")]
    [ProducesResponseType(typeof(AdminDashboardSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminDashboardSummaryDto>> GetSummary(
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminDashboardQuery(fromUtc, toUtc);
        var summary = await _adminDashboardService.GetSummaryAsync(query, cancellationToken);
        return Ok(summary);
    }

    [HttpGet("analytics")]
    [ProducesResponseType(typeof(AdminDashboardAnalyticsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminDashboardAnalyticsDto>> GetAnalytics(
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? currency = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminDashboardQuery(fromUtc, toUtc, currency);
        var analytics = await _adminDashboardService.GetAnalyticsAsync(query, cancellationToken);
        return Ok(analytics);
    }
}

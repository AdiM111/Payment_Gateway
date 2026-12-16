using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Administrative endpoints for cross-merchant refund inspection and authorized refund initiation.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminRefundsController : ControllerBase
{
    private readonly IAdminRefundQueryService _adminRefundQueryService;
    private readonly IRefundService _refundService;

    public AdminRefundsController(
        IAdminRefundQueryService adminRefundQueryService,
        IRefundService refundService)
    {
        _adminRefundQueryService = adminRefundQueryService;
        _refundService = refundService;
    }

    [HttpGet("refunds")]
    [ProducesResponseType(typeof(AdminRefundPageResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminRefundPageResult>> ListRefunds(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] string? paymentId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListRefundsQuery(
            pageSize,
            cursor,
            search,
            status,
            merchantId,
            paymentId,
            fromUtc,
            toUtc,
            sortBy,
            sortDirection);

        return Ok(await _adminRefundQueryService.ListRefundsAsync(query, cancellationToken));
    }

    [HttpGet("refunds/{id}")]
    [ProducesResponseType(typeof(AdminRefundDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminRefundDetailsDto>> GetRefundDetails(
        string id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _adminRefundQueryService.GetRefundDetailsAsync(id, cancellationToken));
    }

    /// <summary>
    /// Initiates an authorized Admin full or partial refund reusing the Phase 5 IRefundService workflow.
    /// </summary>
    [HttpPost("payments/{paymentId}/refunds")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [EnableRateLimiting(RateLimitPolicies.RefundCreate)]
    [ProducesResponseType(typeof(RefundDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(RefundDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RefundDto>> InitiateRefund(
        string paymentId,
        [FromBody] CreateRefundRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var result = await _refundService.CreateAdminRefundAsync(
            paymentId,
            request ?? new CreateRefundRequest(),
            idempotencyKey ?? string.Empty,
            actor,
            cancellationToken);

        if (result.IsIdempotentReplay)
        {
            Response.Headers["X-Idempotent-Replay"] = "true";
        }

        if (result.HttpStatusCode == StatusCodes.Status202Accepted)
        {
            return Accepted(result.Refund);
        }

        if (result.HttpStatusCode == StatusCodes.Status201Created)
        {
            return CreatedAtAction(
                nameof(GetRefundDetails),
                new { id = result.Refund.PublicId },
                result.Refund);
        }

        return StatusCode(result.HttpStatusCode, result.Refund);
    }
}

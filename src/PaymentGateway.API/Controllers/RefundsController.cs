using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Merchant-authenticated endpoints for full and partial refund orchestration and tracking.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Authorize(AuthenticationSchemes = AuthConstants.MerchantScheme)]
public sealed class RefundsController : ControllerBase
{
    private readonly IRefundService _refundService;

    public RefundsController(IRefundService refundService)
    {
        _refundService = refundService;
    }

    /// <summary>
    /// Creates a full or partial refund for a captured payment with Idempotency-Key protection.
    /// </summary>
    /// <remarks>
    /// Sample request:
    ///
    ///     POST /api/v1/payments/pay_xxxx/refunds
    ///     Authorization: Bearer pg_test_xxxx.yyyy
    ///     Idempotency-Key: refund-order-1001-1
    ///     {
    ///       "amount": 1000,
    ///       "reason": "Partial item return",
    ///       "merchantReference": "REF-1001",
    ///       "metadata": { "ticketId": "SUP-42" }
    ///     }
    ///
    /// Omit "amount" to refund the full remaining refundable balance.
    /// Returns 201 Created (Succeeded/Failed) or 202 Accepted (Pending/Processing/Unknown).
    /// </remarks>
    [HttpPost("payments/{paymentId}/refunds")]
    [Authorize(Policy = AuthConstants.Policies.RefundsWrite)]
    [EnableRateLimiting(RateLimitPolicies.RefundCreate)]
    [RequestTimeout("payment-mutation")]
    [ProducesResponseType(typeof(RefundDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(RefundDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<RefundDto>> CreateRefund(
        string paymentId,
        [FromBody] CreateRefundRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _refundService.CreateRefundAsync(
            paymentId,
            request ?? new CreateRefundRequest(),
            idempotencyKey ?? string.Empty,
            cancellationToken);

        if (result.IsIdempotentReplay)
        {
            Response.Headers["X-Idempotent-Replay"] = "true";
        }

        if (result.HttpStatusCode == StatusCodes.Status202Accepted)
        {
            var location = Url.Action(nameof(GetRefundById), new { refundId = result.Refund.PublicId });
            return Accepted(location, result.Refund);
        }

        if (result.HttpStatusCode == StatusCodes.Status201Created)
        {
            return CreatedAtAction(
                nameof(GetRefundById),
                new { refundId = result.Refund.PublicId },
                result.Refund);
        }

        return StatusCode(result.HttpStatusCode, result.Refund);
    }

    /// <summary>
    /// Lists paginated refunds belonging to a merchant-owned payment.
    /// </summary>
    [HttpGet("payments/{paymentId}/refunds")]
    [Authorize(Policy = AuthConstants.Policies.RefundsRead)]
    [ProducesResponseType(typeof(PagedResult<RefundDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<RefundDto>>> ListRefundsForPayment(
        string paymentId,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _refundService.ListByPaymentAsync(
            paymentId,
            new ListRefundsQuery(pageSize, cursor),
            cancellationToken);

        return Ok(result);
    }

    /// <summary>
    /// Retrieves a single refund owned by the authenticated merchant.
    /// </summary>
    [HttpGet("refunds/{refundId}")]
    [Authorize(Policy = AuthConstants.Policies.RefundsRead)]
    [ProducesResponseType(typeof(RefundDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RefundDto>> GetRefundById(
        string refundId,
        CancellationToken cancellationToken)
    {
        var refund = await _refundService.GetRefundAsync(refundId, cancellationToken);
        return Ok(refund);
    }
}

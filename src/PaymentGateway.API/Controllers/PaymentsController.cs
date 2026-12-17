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
/// Merchant-authenticated endpoints for payment creation, authorization, capture, cancellation, and retrieval.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/payments")]
[Authorize(AuthenticationSchemes = AuthConstants.MerchantScheme)]
public sealed class PaymentsController : ControllerBase
{
    private readonly IPaymentService _paymentService;

    public PaymentsController(IPaymentService paymentService)
    {
        _paymentService = paymentService;
    }

    /// <summary>
    /// Creates a new payment using the configured payment provider and enforces Idempotency-Key deduplication.
    /// </summary>
    /// <remarks>
    /// Sample request:
    ///
    ///     POST /api/v1/payments
    ///     Authorization: Bearer pg_test_xxxx.yyyy
    ///     Idempotency-Key: order-1001-create
    ///     {
    ///       "amount": 2500,
    ///       "currency": "USD",
    ///       "merchantReference": "ORDER-1001",
    ///       "description": "Checkout order 1001",
    ///       "returnUrl": "https://merchant.example.com/return",
    ///       "metadata": { "orderId": "1001" },
    ///       "captureImmediately": false
    ///     }
    ///
    /// Return status codes: 201 Created (Authorized/Captured/Failed), 202 Accepted (RequiresAction/Processing/Unknown), 400/422 Validation/Domain error, 409 Idempotency conflict or duplicate merchantReference.
    /// </remarks>
    [HttpPost]
    [Authorize(Policy = AuthConstants.Policies.PaymentsWrite)]
    [EnableRateLimiting(RateLimitPolicies.PaymentCreate)]
    [RequestTimeout("payment-mutation")]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<PaymentDto>> CreatePayment(
        [FromBody] CreatePaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _paymentService.CreatePaymentAsync(
            request,
            idempotencyKey ?? string.Empty,
            cancellationToken);

        return ToActionResult(result, includeLocation: true);
    }

    /// <summary>
    /// Retrieves a single payment owned by the authenticated merchant.
    /// </summary>
    [HttpGet("{paymentId}")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsRead)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PaymentDto>> GetPaymentById(
        string paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await _paymentService.GetPaymentAsync(paymentId, cancellationToken);
        return Ok(payment);
    }

    /// <summary>
    /// Lists payments owned by the authenticated merchant with cursor pagination and filters.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = AuthConstants.Policies.PaymentsRead)]
    [ProducesResponseType(typeof(PagedResult<PaymentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<PaymentDto>>> ListPayments(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? status = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? merchantReference = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _paymentService.ListPaymentsAsync(
            new ListPaymentsQuery(pageSize, cursor, status, fromUtc, toUtc, merchantReference),
            cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Authorizes an eligible payment (e.g., Created or RequiresAction) with idempotency.
    /// </summary>
    [HttpPost("{paymentId}/authorize")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsWrite)]
    [EnableRateLimiting(RateLimitPolicies.PaymentCreate)]
    [RequestTimeout("payment-mutation")]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PaymentDto>> AuthorizePayment(
        string paymentId,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _paymentService.AuthorizePaymentAsync(
            paymentId,
            idempotencyKey ?? string.Empty,
            cancellationToken);

        return ToActionResult(result, includeLocation: false);
    }

    /// <summary>
    /// Verifies client checkout completion (order, payment, and provider HMAC signature) against authoritative provider state.
    /// </summary>
    [HttpPost("{paymentId}/verify")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsWrite)]
    [EnableRateLimiting(RateLimitPolicies.PaymentCreate)]
    [RequestTimeout("payment-mutation")]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PaymentDto>> VerifyPayment(
        string paymentId,
        [FromBody] VerifyPaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _paymentService.VerifyPaymentAsync(
            paymentId,
            request,
            idempotencyKey ?? string.Empty,
            cancellationToken);

        return ToActionResult(result, includeLocation: false);
    }

    /// <summary>
    /// Captures an authorized payment (full or partial where supported) with idempotency.
    /// </summary>
    [HttpPost("{paymentId}/capture")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsWrite)]
    [EnableRateLimiting(RateLimitPolicies.PaymentCreate)]
    [RequestTimeout("payment-mutation")]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PaymentDto>> CapturePayment(
        string paymentId,
        [FromBody] CapturePaymentRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _paymentService.CapturePaymentAsync(
            paymentId,
            request ?? new CapturePaymentRequest(),
            idempotencyKey ?? string.Empty,
            cancellationToken);

        return ToActionResult(result, includeLocation: false);
    }

    /// <summary>
    /// Cancels an eligible payment (Created, RequiresAction, Processing, or Authorized).
    /// </summary>
    [HttpPost("{paymentId}/cancel")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsWrite)]
    [RequestTimeout("payment-mutation")]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PaymentDto>> CancelPayment(
        string paymentId,
        [FromBody] CancelPaymentRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _paymentService.CancelPaymentAsync(
            paymentId,
            request,
            idempotencyKey,
            cancellationToken);

        return ToActionResult(result, includeLocation: false);
    }

    private ActionResult<PaymentDto> ToActionResult(PaymentOperationResult result, bool includeLocation)
    {
        if (result.IsIdempotentReplay)
        {
            Response.Headers["X-Idempotent-Replay"] = "true";
        }

        if (result.HttpStatusCode == StatusCodes.Status202Accepted)
        {
            var location = Url.Action(nameof(GetPaymentById), new { paymentId = result.Payment.PublicId });
            return Accepted(location, result.Payment);
        }

        if (includeLocation && result.HttpStatusCode == StatusCodes.Status201Created)
        {
            return CreatedAtAction(
                nameof(GetPaymentById),
                new { paymentId = result.Payment.PublicId },
                result.Payment);
        }

        return StatusCode(result.HttpStatusCode, result.Payment);
    }
}

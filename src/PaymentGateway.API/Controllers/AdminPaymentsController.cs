using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Read-only administrative endpoints for cross-merchant payment and transaction attempt inspection.
/// Restricted strictly to AdminProvisioning authentication and never exposes sensitive card data or secrets.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminPaymentsController : ControllerBase
{
    private readonly IAdminPaymentQueryService _adminPaymentQueryService;

    public AdminPaymentsController(IAdminPaymentQueryService adminPaymentQueryService)
    {
        _adminPaymentQueryService = adminPaymentQueryService;
    }

    [HttpGet("payments")]
    [ProducesResponseType(typeof(PagedResult<AdminPaymentSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminPaymentSummaryDto>>> ListPayments(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] string? currency = null,
        [FromQuery] long? minAmount = null,
        [FromQuery] long? maxAmount = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListPaymentsQuery(
            pageSize,
            cursor,
            search,
            status,
            merchantId,
            currency,
            minAmount,
            maxAmount,
            fromUtc,
            toUtc,
            sortBy,
            sortDirection);

        return Ok(await _adminPaymentQueryService.ListPaymentsAsync(query, cancellationToken));
    }

    [HttpGet("payments/{paymentId}")]
    [ProducesResponseType(typeof(AdminPaymentDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminPaymentDetailsDto>> GetPaymentDetails(
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _adminPaymentQueryService.GetPaymentDetailsAsync(paymentId, cancellationToken));
    }

    [HttpGet("transactions")]
    [ProducesResponseType(typeof(PagedResult<AdminTransactionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminTransactionDto>>> ListTransactions(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? operation = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] string? paymentId = null,
        [FromQuery] long? minAmount = null,
        [FromQuery] long? maxAmount = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListTransactionsQuery(
            pageSize,
            cursor,
            search,
            status,
            operation,
            merchantId,
            paymentId,
            minAmount,
            maxAmount,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _adminPaymentQueryService.ListTransactionsAsync(query, cancellationToken));
    }
}

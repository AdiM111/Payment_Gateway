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
/// Privileged administrative endpoints for merchant provisioning and API credential lifecycle.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminMerchantsController : ControllerBase
{
    private readonly IMerchantService _merchantService;
    private readonly IApiCredentialService _credentialService;

    public AdminMerchantsController(
        IMerchantService merchantService,
        IApiCredentialService credentialService)
    {
        _merchantService = merchantService;
        _credentialService = credentialService;
    }

    [HttpPost("merchants")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MerchantDto>> CreateMerchant(
        [FromBody] CreateMerchantRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var created = await _merchantService.CreateAsync(request, actor, cancellationToken);
        return CreatedAtAction(nameof(GetMerchantById), new { id = created.PublicId }, created);
    }

    [HttpGet("merchants")]
    [ProducesResponseType(typeof(PagedResult<MerchantDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<MerchantDto>>> GetMerchants(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _merchantService.ListAsync(
            new AdminListMerchantsQuery(
                pageSize,
                cursor,
                search,
                status,
                fromUtc,
                toUtc,
                sortBy,
                sortDirection),
            cancellationToken);
        return Ok(result);
    }

    [HttpGet("merchants/{id}")]
    [ProducesResponseType(typeof(MerchantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantDto>> GetMerchantById(
        string id,
        CancellationToken cancellationToken)
    {
        var merchant = await _merchantService.GetByPublicIdAsync(id, cancellationToken);
        return Ok(merchant);
    }

    [HttpGet("merchants/{id}/payments/summary")]
    [ProducesResponseType(typeof(AdminMerchantPaymentSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminMerchantPaymentSummaryDto>> GetMerchantPaymentSummary(
        string id,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var summary = await _merchantService.GetPaymentSummaryAsync(
            new AdminMerchantPaymentSummaryQuery(id, fromUtc, toUtc),
            cancellationToken);
        return Ok(summary);
    }

    [HttpPut("merchants/{id}")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MerchantDto>> UpdateMerchant(
        string id,
        [FromBody] UpdateMerchantRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var updated = await _merchantService.UpdateAsync(id, request, actor, cancellationToken);
        return Ok(updated);
    }

    [HttpPost("merchants/{id}/activate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantDto>> ActivateMerchant(
        string id,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var updated = await _merchantService.ActivateAsync(id, actor, cancellationToken);
        return Ok(updated);
    }

    [HttpPost("merchants/{id}/deactivate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [ProducesResponseType(typeof(MerchantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MerchantDto>> DeactivateMerchant(
        string id,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var updated = await _merchantService.DeactivateAsync(id, actor, cancellationToken);
        return Ok(updated);
    }

    [HttpPost("merchants/{id}/credentials")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [EnableRateLimiting(RateLimitPolicies.CredentialManage)]
    [ProducesResponseType(typeof(CreatedApiCredentialDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<CreatedApiCredentialDto>> GenerateCredential(
        string id,
        [FromBody] CreateApiCredentialRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var created = await _credentialService.GenerateAsync(id, request, actor, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpGet("merchants/{id}/credentials")]
    [ProducesResponseType(typeof(IReadOnlyCollection<ApiCredentialDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<ApiCredentialDto>>> ListCredentials(
        string id,
        CancellationToken cancellationToken)
    {
        var credentials = await _credentialService.ListByMerchantAsync(id, cancellationToken);
        return Ok(credentials);
    }

    [HttpPost("credentials/{id}/revoke")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [EnableRateLimiting(RateLimitPolicies.CredentialManage)]
    [ProducesResponseType(typeof(ApiCredentialDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ApiCredentialDto>> RevokeCredential(
        string id,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var revoked = await _credentialService.RevokeAsync(id, actor, cancellationToken);
        return Ok(revoked);
    }

    [HttpPost("credentials/{id}/rotate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [EnableRateLimiting(RateLimitPolicies.CredentialManage)]
    [ProducesResponseType(typeof(CreatedApiCredentialDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<CreatedApiCredentialDto>> RotateCredential(
        string id,
        [FromBody] RotateApiCredentialRequest? request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var rotated = await _credentialService.RotateAsync(
            id,
            request ?? new RotateApiCredentialRequest(),
            actor,
            cancellationToken);
        return Ok(rotated);
    }
}

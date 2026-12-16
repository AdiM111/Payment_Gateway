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
/// Privileged administrative endpoints for cross-merchant API credential inspection, revocation, and rotation.
/// Never returns raw secrets or credential hashes in list/details responses; new plaintext keys are returned once upon creation or rotation.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/api-credentials")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminApiCredentialsController : ControllerBase
{
    private readonly IAdminApiCredentialQueryService _queryService;
    private readonly IApiCredentialService _credentialService;

    public AdminApiCredentialsController(
        IAdminApiCredentialQueryService queryService,
        IApiCredentialService credentialService)
    {
        _queryService = queryService;
        _credentialService = credentialService;
    }

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminApiCredentialSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminApiCredentialSummaryDto>>> ListCredentials(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] string? environment = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListApiCredentialsQuery(
            pageSize,
            cursor,
            search,
            merchantId,
            environment,
            status,
            sortDirection);

        return Ok(await _queryService.ListCredentialsAsync(query, cancellationToken));
    }

    [HttpGet("{id}")]
    [ProducesResponseType(typeof(AdminApiCredentialDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminApiCredentialDetailsDto>> GetCredentialDetails(
        string id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _queryService.GetCredentialDetailsAsync(id, cancellationToken));
    }

    [HttpPost("{id}/revoke")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [EnableRateLimiting(RateLimitPolicies.CredentialManage)]
    [ProducesResponseType(typeof(ApiCredentialDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ApiCredentialDto>> RevokeCredential(
        string id,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "admin:unknown";
        var revoked = await _credentialService.RevokeAsync(id, actor, cancellationToken);
        return Ok(revoked);
    }

    [HttpPost("{id}/rotate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminWrite)]
    [EnableRateLimiting(RateLimitPolicies.CredentialManage)]
    [ProducesResponseType(typeof(CreatedApiCredentialDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<CreatedApiCredentialDto>> RotateCredential(
        string id,
        [FromBody] RotateApiCredentialRequest? request,
        CancellationToken cancellationToken = default)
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

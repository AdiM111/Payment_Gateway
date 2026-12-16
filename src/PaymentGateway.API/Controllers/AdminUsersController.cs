using System.Security.Claims;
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
/// Privileged Admin user provisioning and RBAC management endpoints.
/// Initial SuperAdmin bootstrap uses the protected AdminProvisioning scheme and locks once a SuperAdmin exists.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/users")]
public sealed class AdminUsersController : ControllerBase
{
    private readonly IAdminUserService _adminUserService;
    private readonly IAdminMfaService _mfaService;

    public AdminUsersController(
        IAdminUserService adminUserService,
        IAdminMfaService mfaService)
    {
        _adminUserService = adminUserService;
        _mfaService = mfaService;
    }

    [HttpPost("bootstrap")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminProvisioningScheme)]
    [ProducesResponseType(typeof(AdminUserSummaryDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminUserSummaryDto>> BootstrapSuperAdmin(
        [FromBody] CreateAdminUserRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:provisioning";
        var created = await _adminUserService.CreateUserAsync(
            request,
            actor,
            isBootstrapOnly: true,
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpGet]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(IReadOnlyCollection<AdminUserSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyCollection<AdminUserSummaryDto>>> ListUsers(
        CancellationToken cancellationToken)
    {
        return Ok(await _adminUserService.ListUsersAsync(cancellationToken));
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(AdminUserSummaryDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminUserSummaryDto>> CreateUser(
        [FromBody] CreateAdminUserRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:superadmin";
        var created = await _adminUserService.CreateUserAsync(
            request,
            actor,
            isBootstrapOnly: false,
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut("{id:guid}/role")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(AdminUserSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminUserSummaryDto>> UpdateRole(
        Guid id,
        [FromBody] UpdateAdminUserRoleRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:superadmin";
        Guid? actingId = Guid.TryParse(
            User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var parsed)
            ? parsed
            : null;

        return Ok(await _adminUserService.UpdateRoleAsync(id, request, actor, actingId, cancellationToken));
    }

    [HttpPost("{id:guid}/activate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(AdminUserSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminUserSummaryDto>> ActivateUser(
        Guid id,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:superadmin";
        Guid? actingId = Guid.TryParse(
            User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var parsed)
            ? parsed
            : null;

        return Ok(await _adminUserService.SetActiveStatusAsync(id, true, actor, actingId, cancellationToken));
    }

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(AdminUserSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminUserSummaryDto>> DeactivateUser(
        Guid id,
        CancellationToken cancellationToken)
    {
        var actor = User.Identity?.Name ?? "admin:superadmin";
        Guid? actingId = Guid.TryParse(
            User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var parsed)
            ? parsed
            : null;

        return Ok(await _adminUserService.SetActiveStatusAsync(id, false, actor, actingId, cancellationToken));
    }

    [HttpPost("{id:guid}/mfa/reset")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [ProducesResponseType(typeof(AuthMessageResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AuthMessageResponseDto>> ResetUserMfa(
        Guid id,
        [FromBody] AdminResetUserMfaRequest request,
        CancellationToken cancellationToken)
    {
        Guid? actingId = Guid.TryParse(
            User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var parsed)
            ? parsed
            : null;

        if (!actingId.HasValue)
        {
            throw new PaymentGateway.Application.Exceptions.UnauthorizedException(
                "invalid_superadmin_token",
                "Authenticated SuperAdmin JWT subject is required to perform MFA recovery resets.");
        }

        var actor = User.Identity?.Name ?? "admin:superadmin";
        await _mfaService.ResetUserMfaAsync(id, actingId.Value, actor, request, cancellationToken);
        return Ok(new AuthMessageResponseDto("Target administrator MFA credentials and recovery codes have been reset."));
    }
}

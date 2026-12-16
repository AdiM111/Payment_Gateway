using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Merchant-authenticated endpoints used to verify API key identity, scopes, and tenant isolation.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/merchant")]
[Authorize(AuthenticationSchemes = AuthConstants.MerchantScheme)]
public sealed class MerchantContextController : ControllerBase
{
    private readonly IMerchantContext _merchantContext;
    private readonly IMerchantService _merchantService;
    private readonly IApiCredentialService _credentialService;

    public MerchantContextController(
        IMerchantContext merchantContext,
        IMerchantService merchantService,
        IApiCredentialService credentialService)
    {
        _merchantContext = merchantContext;
        _merchantService = merchantService;
        _credentialService = credentialService;
    }

    [HttpGet("me")]
    [ProducesResponseType(typeof(AuthenticatedMerchantProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthenticatedMerchantProfileDto>> GetMe(CancellationToken cancellationToken)
    {
        var merchantPublicId = _merchantContext.MerchantPublicId
            ?? throw new ForbiddenException("missing_merchant_context", "Authenticated merchant context is missing.");

        var merchant = await _merchantService.GetByPublicIdAsync(merchantPublicId, cancellationToken);

        return Ok(new AuthenticatedMerchantProfileDto(
            merchant.PublicId,
            merchant.Name,
            merchant.Status,
            merchant.AllowedCurrencies,
            _merchantContext.CredentialPublicId ?? string.Empty,
            _merchantContext.Scopes));
    }

    [HttpGet("credentials")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsRead)]
    [ProducesResponseType(typeof(IReadOnlyCollection<ApiCredentialDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyCollection<ApiCredentialDto>>> GetOwnCredentials(
        CancellationToken cancellationToken)
    {
        var merchantPublicId = _merchantContext.MerchantPublicId
            ?? throw new ForbiddenException("missing_merchant_context", "Authenticated merchant context is missing.");

        var credentials = await _credentialService.ListByMerchantAsync(merchantPublicId, cancellationToken);
        return Ok(credentials);
    }

    [HttpGet("tenants/{merchantPublicId}")]
    [Authorize(Policy = AuthConstants.Policies.PaymentsRead)]
    [ProducesResponseType(typeof(MerchantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<MerchantDto>> GetScopedTenant(
        string merchantPublicId,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(merchantPublicId, _merchantContext.MerchantPublicId, StringComparison.Ordinal))
        {
            throw new ForbiddenException(
                "cross_merchant_access_denied",
                "You cannot access another merchant's resources.");
        }

        var merchant = await _merchantService.GetByPublicIdAsync(merchantPublicId, cancellationToken);
        return Ok(merchant);
    }
}

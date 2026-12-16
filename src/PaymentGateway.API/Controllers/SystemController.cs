using System.Reflection;
using System.Runtime.InteropServices;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Diagnostic and foundation metadata endpoints for verifying API versioning and correlation.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
public sealed class SystemController : ControllerBase
{
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IHostEnvironment _environment;

    public SystemController(
        IClock clock,
        ICorrelationContext correlationContext,
        IHostEnvironment environment)
    {
        _clock = clock;
        _correlationContext = correlationContext;
        _environment = environment;
    }

    [HttpGet("info")]
    [ProducesResponseType(typeof(SystemInfoResponse), StatusCodes.Status200OK)]
    public ActionResult<SystemInfoResponse> GetInfo()
    {
        var exposeDetails = _environment.IsDevelopment() ||
                            _environment.IsEnvironment("Testing") ||
                            (User.Identity?.IsAuthenticated ?? false);

        var version = exposeDetails
            ? Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "1.0.0.0"
            : null;
        var runtime = exposeDetails
            ? RuntimeInformation.FrameworkDescription
            : null;

        return Ok(new SystemInfoResponse(
            Service: "PaymentGateway.API",
            Phase: "Phase 1 - Foundation",
            Environment: _environment.EnvironmentName,
            UtcNow: _clock.UtcNow,
            CorrelationId: _correlationContext.CorrelationId,
            Version: version,
            Runtime: runtime));
    }
}

public sealed record SystemInfoResponse(
    string Service,
    string Phase,
    string Environment,
    DateTimeOffset UtcNow,
    string CorrelationId,
    string? Version = null,
    string? Runtime = null);


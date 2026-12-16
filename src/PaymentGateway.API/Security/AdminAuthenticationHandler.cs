using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Security;

/// <summary>
/// Authenticates privileged admin provisioning requests.
/// Rejects merchant API keys and fails closed when no admin key is configured or in production without MFA.
/// </summary>
public sealed class AdminAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IOptionsMonitor<AdminAuthOptions> _adminOptions;
    private readonly IHostEnvironment _environment;

    public AdminAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptionsMonitor<AdminAuthOptions> adminOptions,
        IHostEnvironment environment)
        : base(options, logger, encoder)
    {
        _adminOptions = adminOptions;
        _environment = environment;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var adminConfig = _adminOptions.CurrentValue;
        if (!adminConfig.Enabled)
        {
            return Task.FromResult(AuthenticateResult.Fail("Admin authentication is disabled."));
        }

        var isNonDevEnvironment = !_environment.IsDevelopment() && !_environment.IsEnvironment("Testing");
        if (isNonDevEnvironment && (adminConfig.RequireMfaInProduction || !adminConfig.AllowStaticProvisioningKey))
        {
            return Task.FromResult(AuthenticateResult.Fail(
                "Static provisioning keys are disabled in production. Configure an MFA-backed admin identity provider."));
        }

        if (!adminConfig.AllowStaticProvisioningKey)
        {
            return Task.FromResult(AuthenticateResult.Fail("Static admin provisioning key authentication is disabled."));
        }

        // Never treat a Bearer merchant API key as an admin credential.
        var authHeader = Request.Headers[AuthConstants.Headers.Authorization].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.Fail("Merchant API keys cannot access admin endpoints."));
        }

        var incomingKey = ExtractAdminKey(authHeader);
        if (string.IsNullOrWhiteSpace(incomingKey))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (!VerifyConfiguredAdminKey(incomingKey, adminConfig))
        {
            Logger.LogWarning("Rejected invalid admin provisioning credential attempt.");
            return Task.FromResult(AuthenticateResult.Fail("Invalid admin credentials."));
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "admin:provisioning"),
            new Claim(ClaimTypes.Name, "admin:provisioning"),
            new Claim(ClaimTypes.Role, "Admin")
        };

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.ContentType = "application/problem+json";

        var correlationId = Context.RequestServices.GetService<ICorrelationContext>()?.CorrelationId
            ?? Context.TraceIdentifier;

        var problem = new ProblemDetails
        {
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.2",
            Title = "Admin authentication required.",
            Detail = "Provide a valid admin provisioning credential via X-Admin-Key.",
            Status = StatusCodes.Status401Unauthorized,
            Instance = Request.Path
        };
        problem.Extensions["correlationId"] = correlationId;

        await Response.WriteAsJsonAsync(problem);
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.ContentType = "application/problem+json";

        var correlationId = Context.RequestServices.GetService<ICorrelationContext>()?.CorrelationId
            ?? Context.TraceIdentifier;

        var problem = new ProblemDetails
        {
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4",
            Title = "Admin access forbidden.",
            Detail = "You do not have permission to perform this administrative operation.",
            Status = StatusCodes.Status403Forbidden,
            Instance = Request.Path
        };
        problem.Extensions["correlationId"] = correlationId;

        await Response.WriteAsJsonAsync(problem);
    }

    private string? ExtractAdminKey(string? authHeader)
    {
        var headerKey = Request.Headers[AuthConstants.Headers.AdminKey].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerKey))
        {
            return headerKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(authHeader) &&
            authHeader.StartsWith("Admin ", StringComparison.OrdinalIgnoreCase))
        {
            return authHeader["Admin ".Length..].Trim();
        }

        return null;
    }

    private static bool VerifyConfiguredAdminKey(string incomingKey, AdminAuthOptions config)
    {
        var incomingHash = SHA256.HashData(Encoding.UTF8.GetBytes(incomingKey));

        if (!string.IsNullOrWhiteSpace(config.ProvisioningKeyHash))
        {
            try
            {
                var expectedHash = Convert.FromHexString(config.ProvisioningKeyHash.Trim());
                return expectedHash.Length == incomingHash.Length &&
                       CryptographicOperations.FixedTimeEquals(incomingHash, expectedHash);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(config.ProvisioningKey))
        {
            var configuredHash = SHA256.HashData(Encoding.UTF8.GetBytes(config.ProvisioningKey));
            return CryptographicOperations.FixedTimeEquals(incomingHash, configuredHash);
        }

        return false;
    }
}

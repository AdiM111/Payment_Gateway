using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Security;

namespace PaymentGateway.API.Security;

/// <summary>
/// Authenticates merchant-facing requests using Authorization Bearer/ApiKey credentials.
/// </summary>
public sealed class MerchantAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IApiCredentialService _credentialService;
    private readonly MerchantContext _merchantContext;

    public MerchantAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IApiCredentialService credentialService,
        MerchantContext merchantContext)
        : base(options, logger, encoder)
    {
        _credentialService = credentialService;
        _merchantContext = merchantContext;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var rawHeader = Request.Headers[AuthConstants.Headers.Authorization].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(rawHeader))
        {
            return AuthenticateResult.NoResult();
        }

        string? rawApiKey = null;
        if (rawHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            rawApiKey = rawHeader["Bearer ".Length..].Trim();
        }
        else if (rawHeader.StartsWith("ApiKey ", StringComparison.OrdinalIgnoreCase))
        {
            rawApiKey = rawHeader["ApiKey ".Length..].Trim();
        }

        if (string.IsNullOrWhiteSpace(rawApiKey))
        {
            return AuthenticateResult.NoResult();
        }

        // Ignore 3-segment JWT tokens so Admin Bearer requests do not generate merchant auth failure audits.
        if (rawApiKey.Count(c => c == '.') == 2 &&
            !rawApiKey.StartsWith("pg_test_", StringComparison.Ordinal) &&
            !rawApiKey.StartsWith("pg_live_", StringComparison.Ordinal))
        {
            return AuthenticateResult.NoResult();
        }

        var result = await _credentialService.AuthenticateAsync(rawApiKey, Context.RequestAborted);
        if (!result.Succeeded || !result.MerchantId.HasValue || string.IsNullOrWhiteSpace(result.MerchantPublicId))
        {
            return AuthenticateResult.Fail(result.FailureReason ?? "Invalid API key.");
        }

        _merchantContext.SetAuthenticated(
            result.MerchantId.Value,
            result.MerchantPublicId,
            result.CredentialPublicId ?? string.Empty,
            result.Scopes);

        var claims = new List<Claim>
        {
            new(AuthConstants.Claims.MerchantId, result.MerchantId.Value.ToString()),
            new(AuthConstants.Claims.MerchantPublicId, result.MerchantPublicId),
            new(AuthConstants.Claims.CredentialPublicId, result.CredentialPublicId ?? string.Empty)
        };

        foreach (var scope in result.Scopes)
        {
            claims.Add(new Claim(AuthConstants.Claims.Scope, scope));
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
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
            Title = "Authentication failed.",
            Detail = "A valid active merchant API key is required in the Authorization header.",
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
            Title = "Insufficient permissions.",
            Detail = "The API credential lacks the required scope for this operation.",
            Status = StatusCodes.Status403Forbidden,
            Instance = Request.Path
        };
        problem.Extensions["correlationId"] = correlationId;

        await Response.WriteAsJsonAsync(problem);
    }
}

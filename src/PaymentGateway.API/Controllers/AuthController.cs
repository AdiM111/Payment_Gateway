using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Admin authentication endpoints supporting salted PBKDF2 login, short-lived JWTs,
/// HttpOnly cookie refresh-token rotation with CSRF protection, logout revocation, and password management.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly IAdminAuthService _authService;
    private readonly IAdminMfaService _mfaService;
    private readonly IOpaqueTokenService _tokenService;
    private readonly IOptionsMonitor<CookieAuthOptions> _cookieOptions;
    private readonly IHostEnvironment _environment;

    public AuthController(
        IAdminAuthService authService,
        IAdminMfaService mfaService,
        IOpaqueTokenService tokenService,
        IOptionsMonitor<CookieAuthOptions> cookieOptions,
        IHostEnvironment environment)
    {
        _authService = authService;
        _mfaService = mfaService;
        _tokenService = tokenService;
        _cookieOptions = cookieOptions;
        _environment = environment;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.AuthLogin)]
    [ProducesResponseType(typeof(AuthLoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthLoginResponseDto>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var session = await _authService.LoginAsync(request, clientIp, cancellationToken);

        if (session.RequiresMfa)
        {
            ClearSessionCookies(_cookieOptions.CurrentValue);
            return Ok(new AuthLoginResponseDto(
                null,
                null,
                null,
                session.User,
                RequiresMfa: true,
                MfaChallengeToken: session.MfaChallengeToken,
                ChallengeExpiresAtUtc: session.ChallengeExpiresAtUtc,
                MfaEnrollmentRequired: false));
        }

        if (session.MfaEnrollmentRequired)
        {
            ClearSessionCookies(_cookieOptions.CurrentValue);
            return Ok(new AuthLoginResponseDto(
                session.AccessToken,
                session.ExpiresAtUtc,
                null,
                session.User,
                RequiresMfa: false,
                MfaChallengeToken: null,
                ChallengeExpiresAtUtc: null,
                MfaEnrollmentRequired: true));
        }

        var csrfToken = _tokenService.GenerateToken(32);
        SetSessionCookies(session, csrfToken);

        return Ok(new AuthLoginResponseDto(
            session.AccessToken,
            session.ExpiresAtUtc,
            csrfToken,
            session.User));
    }

    [HttpPost("mfa/verify")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [ProducesResponseType(typeof(AuthLoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthLoginResponseDto>> VerifyMfaChallenge(
        [FromBody] MfaChallengeVerifyRequest request,
        CancellationToken cancellationToken)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var session = await _authService.VerifyMfaChallengeAsync(request, clientIp, cancellationToken);

        var csrfToken = _tokenService.GenerateToken(32);
        SetSessionCookies(session, csrfToken);

        return Ok(new AuthLoginResponseDto(
            session.AccessToken,
            session.ExpiresAtUtc,
            csrfToken,
            session.User));
    }

    [HttpGet("mfa/status")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [ProducesResponseType(typeof(MfaStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<MfaStatusDto>> GetMfaStatus(CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        return Ok(await _mfaService.GetStatusAsync(userId, cancellationToken));
    }

    [HttpPost("mfa/enroll")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [ProducesResponseType(typeof(MfaEnrollmentSetupDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MfaEnrollmentSetupDto>> BeginMfaEnrollment(CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        return Ok(await _mfaService.BeginEnrollmentAsync(userId, cancellationToken));
    }

    [HttpPost("mfa/enroll/confirm")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [ProducesResponseType(typeof(MfaRecoveryCodesResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<MfaRecoveryCodesResponseDto>> ConfirmMfaEnrollment(
        [FromBody] ConfirmMfaEnrollmentRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        return Ok(await _mfaService.ConfirmEnrollmentAsync(userId, request, cancellationToken));
    }

    [HttpPost("mfa/recovery-codes/regenerate")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [ProducesResponseType(typeof(MfaRecoveryCodesResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<MfaRecoveryCodesResponseDto>> RegenerateRecoveryCodes(
        [FromBody] MfaReauthActionRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        return Ok(await _mfaService.RegenerateRecoveryCodesAsync(userId, request, cancellationToken));
    }

    [HttpPost("mfa/disable")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [ProducesResponseType(typeof(AuthMessageResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthMessageResponseDto>> DisableMfa(
        [FromBody] MfaReauthActionRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        await _mfaService.DisableMfaAsync(userId, request, cancellationToken);
        return Ok(new AuthMessageResponseDto("Two-factor authentication has been disabled."));
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.AuthLogin)]
    [ProducesResponseType(typeof(AuthLoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthLoginResponseDto>> Refresh(
        [FromBody] RefreshRequest? request,
        CancellationToken cancellationToken)
    {
        var cookieConfig = _cookieOptions.CurrentValue;
        var cookieRefreshToken = Request.Cookies[cookieConfig.RefreshCookieName];
        string? refreshToken;

        if (!string.IsNullOrWhiteSpace(cookieRefreshToken))
        {
            ValidateCsrfToken(cookieConfig);
            refreshToken = cookieRefreshToken;
        }
        else
        {
            refreshToken = request?.RefreshToken;
        }

        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedException("missing_refresh_token", "Refresh token is required.");
        }

        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var session = await _authService.RefreshAsync(refreshToken, clientIp, cancellationToken);

        var csrfToken = _tokenService.GenerateToken(32);
        SetSessionCookies(session, csrfToken);

        return Ok(new AuthLoginResponseDto(
            session.AccessToken,
            session.ExpiresAtUtc,
            csrfToken,
            session.User));
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthMessageResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AuthMessageResponseDto>> Logout(
        [FromBody] LogoutRequest? request,
        CancellationToken cancellationToken)
    {
        var cookieConfig = _cookieOptions.CurrentValue;
        var cookieRefreshToken = Request.Cookies[cookieConfig.RefreshCookieName];
        if (!string.IsNullOrWhiteSpace(cookieRefreshToken))
        {
            ValidateCsrfToken(cookieConfig);
        }

        Guid? userId = Guid.TryParse(
            User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var parsed)
            ? parsed
            : null;

        await _authService.LogoutAsync(
            !string.IsNullOrWhiteSpace(cookieRefreshToken) ? cookieRefreshToken : request?.RefreshToken,
            userId,
            cancellationToken);

        ClearSessionCookies(cookieConfig);
        return Ok(new AuthMessageResponseDto("Logged out and session revoked."));
    }

    [HttpGet("me")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [ProducesResponseType(typeof(CurrentAdminUserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<CurrentAdminUserDto>> GetMe(CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        return Ok(await _authService.GetCurrentUserAsync(userId, cancellationToken));
    }

    [HttpPost("change-password")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminJwtScheme)]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [ProducesResponseType(typeof(AuthMessageResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthMessageResponseDto>> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetAuthenticatedUserId();
        await _authService.ChangePasswordAsync(userId, request, cancellationToken);
        ClearSessionCookies(_cookieOptions.CurrentValue);
        return Ok(new AuthMessageResponseDto("Password updated. All active sessions have been revoked."));
    }

    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [ProducesResponseType(typeof(AuthMessageResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthMessageResponseDto>> ForgotPassword(
        [FromBody] ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        await _authService.RequestPasswordResetAsync(request, cancellationToken);
        return Ok(new AuthMessageResponseDto(
            "If an active administrator account exists for that email, password reset instructions have been issued."));
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [ProducesResponseType(typeof(AuthMessageResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthMessageResponseDto>> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        await _authService.ResetPasswordAsync(request, cancellationToken);
        ClearSessionCookies(_cookieOptions.CurrentValue);
        return Ok(new AuthMessageResponseDto("Password has been reset cleanly. You may now sign in."));
    }

    private Guid GetAuthenticatedUserId()
    {
        var sub = User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(sub, out var userId))
        {
            throw new UnauthorizedException("invalid_user_token", "Authenticated user identifier is missing.");
        }

        return userId;
    }

    private void ValidateCsrfToken(CookieAuthOptions cookieConfig)
    {
        var cookieCsrf = Request.Cookies[cookieConfig.CsrfCookieName];
        var headerCsrf = Request.Headers[AuthConstants.Headers.CsrfToken].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(cookieCsrf) || string.IsNullOrWhiteSpace(headerCsrf))
        {
            throw new ForbiddenException("csrf_validation_failed", "CSRF token validation failed.");
        }

        var expectedBytes = Encoding.UTF8.GetBytes(cookieCsrf);
        var actualBytes = Encoding.UTF8.GetBytes(headerCsrf);
        if (expectedBytes.Length != actualBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            throw new ForbiddenException("csrf_validation_failed", "CSRF token validation failed.");
        }
    }

    private void SetSessionCookies(AuthSessionResult session, string csrfToken)
    {
        var cookieConfig = _cookieOptions.CurrentValue;
        var secure = cookieConfig.ForceSecureCookies ||
                     (!_environment.IsDevelopment() && !_environment.IsEnvironment("Testing")) ||
                     Request.IsHttps;

        Response.Cookies.Append(cookieConfig.RefreshCookieName, session.RefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/api/v1/auth",
            Expires = session.RefreshExpiresAtUtc,
            IsEssential = true
        });

        Response.Cookies.Append(cookieConfig.CsrfCookieName, csrfToken, new CookieOptions
        {
            HttpOnly = false,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = session.RefreshExpiresAtUtc,
            IsEssential = true
        });
    }

    private void ClearSessionCookies(CookieAuthOptions cookieConfig)
    {
        var secure = cookieConfig.ForceSecureCookies ||
                     (!_environment.IsDevelopment() && !_environment.IsEnvironment("Testing")) ||
                     Request.IsHttps;

        Response.Cookies.Delete(cookieConfig.RefreshCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/api/v1/auth"
        });

        Response.Cookies.Delete(cookieConfig.CsrfCookieName, new CookieOptions
        {
            HttpOnly = false,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/"
        });
    }
}

using System.Security.Claims;
using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Notifications;
using PaymentGateway.Infrastructure.Persistence.Context;
using JwtRegisteredClaimNames = Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Admin email/password authentication service with salted PBKDF2 verification, progressive lockout,
/// short-lived JWT access tokens, and rotating hashed refresh tokens with reuse detection.
/// </summary>
public sealed class AdminAuthService : IAdminAuthService
{
    private const string InvalidCredentialsMessage = "Invalid email or password.";

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IOpaqueTokenService _tokenService;
    private readonly IPasswordResetDispatcher _resetDispatcher;
    private readonly ISecurityNotificationService _securityNotifications;
    private readonly MfaSecretProtector _mfaSecretProtector;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IOptionsMonitor<JwtOptions> _jwtOptions;
    private readonly IOptionsMonitor<LockoutOptions> _lockoutOptions;
    private readonly IOptionsMonitor<MfaOptions> _mfaOptions;
    private readonly IOptionsMonitor<EmailOptions> _emailOptions;
    private readonly IValidator<LoginRequest> _loginValidator;
    private readonly IValidator<MfaChallengeVerifyRequest> _mfaVerifyValidator;
    private readonly IValidator<ChangePasswordRequest> _changePasswordValidator;
    private readonly IValidator<ForgotPasswordRequest> _forgotPasswordValidator;
    private readonly IValidator<ResetPasswordRequest> _resetPasswordValidator;

    public AdminAuthService(
        PaymentGatewayDbContext dbContext,
        IPasswordHasher passwordHasher,
        IOpaqueTokenService tokenService,
        IPasswordResetDispatcher resetDispatcher,
        ISecurityNotificationService securityNotifications,
        MfaSecretProtector mfaSecretProtector,
        IClock clock,
        ICorrelationContext correlationContext,
        IOptionsMonitor<JwtOptions> jwtOptions,
        IOptionsMonitor<LockoutOptions> lockoutOptions,
        IOptionsMonitor<MfaOptions> mfaOptions,
        IOptionsMonitor<EmailOptions> emailOptions,
        IValidator<LoginRequest> loginValidator,
        IValidator<MfaChallengeVerifyRequest> mfaVerifyValidator,
        IValidator<ChangePasswordRequest> changePasswordValidator,
        IValidator<ForgotPasswordRequest> forgotPasswordValidator,
        IValidator<ResetPasswordRequest> resetPasswordValidator)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _resetDispatcher = resetDispatcher;
        _securityNotifications = securityNotifications;
        _mfaSecretProtector = mfaSecretProtector;
        _clock = clock;
        _correlationContext = correlationContext;
        _jwtOptions = jwtOptions;
        _lockoutOptions = lockoutOptions;
        _mfaOptions = mfaOptions;
        _emailOptions = emailOptions;
        _loginValidator = loginValidator;
        _mfaVerifyValidator = mfaVerifyValidator;
        _changePasswordValidator = changePasswordValidator;
        _forgotPasswordValidator = forgotPasswordValidator;
        _resetPasswordValidator = resetPasswordValidator;
    }

    public async Task<AuthSessionResult> LoginAsync(
        LoginRequest request,
        string? clientIp,
        CancellationToken cancellationToken = default)
    {
        await _loginValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var normalizedEmail = request.Email.Trim().ToUpperInvariant();
        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (user is null)
        {
            _passwordHasher.VerifyDummy(request.Password);
            await RecordAuthAuditAsync(null, normalizedEmail, "auth.login_failed", "failure", now, "Unknown account", cancellationToken);
            throw new UnauthorizedException("invalid_credentials", InvalidCredentialsMessage);
        }

        if (!user.IsActive)
        {
            _passwordHasher.VerifyDummy(request.Password);
            await RecordAuthAuditAsync(user.Id, user.Email, "auth.login_failed", "failure", now, "Inactive user", cancellationToken);
            throw new UnauthorizedException("invalid_credentials", InvalidCredentialsMessage);
        }

        if (user.IsLockedOut(now))
        {
            _passwordHasher.VerifyDummy(request.Password);
            await RecordAuthAuditAsync(user.Id, user.Email, "auth.login_locked", "failure", now, "Account temporarily locked", cancellationToken);
            throw new UnauthorizedException("account_locked", "Authentication temporarily locked due to repeated failed attempts. Retry later.");
        }

        var (verified, rehashNeeded) = _passwordHasher.VerifyPassword(request.Password, user.PasswordHash, user.PasswordSalt);
        if (!verified)
        {
            var lockout = _lockoutOptions.CurrentValue;
            user.RecordFailedLogin(
                lockout.MaxFailedAttempts,
                TimeSpan.FromMinutes(Math.Max(1, lockout.LockoutMinutes)),
                now);

            _dbContext.AuditEntries.Add(AuditEntry.Record(
                actor: $"admin_user:{user.Email}",
                action: "auth.login_failed",
                resourceType: "AdminUser",
                resourceId: user.Id.ToString("D"),
                outcome: "failure",
                utcNow: now,
                correlationId: _correlationContext.CorrelationId,
                details: user.IsLockedOut(now) ? "Invalid password; account locked" : "Invalid password"));

            await _dbContext.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedException("invalid_credentials", InvalidCredentialsMessage);
        }

        if (rehashNeeded)
        {
            var (upgradedHash, upgradedSalt) = _passwordHasher.HashPassword(request.Password);
            user.UpdatePassword(upgradedHash, upgradedSalt, now, clearMustChange: false);
        }

        var mfaOpts = _mfaOptions.CurrentValue;

        if (user.MfaEnabled)
        {
            await _dbContext.MfaChallenges
                .Where(c => c.UserId == user.Id && c.ConsumedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAtUtc, now), cancellationToken);

            var rawChallengeToken = _tokenService.GenerateToken(32);
            var challengeHash = _tokenService.HashToken(rawChallengeToken);
            var challengeExpiry = now.AddMinutes(Math.Clamp(mfaOpts.ChallengeExpiryMinutes, 1, 30));
            var challengeEntity = MfaChallenge.Create(user.Id, challengeHash, now, challengeExpiry, clientIp);

            _dbContext.MfaChallenges.Add(challengeEntity);
            _dbContext.AuditEntries.Add(AuditEntry.Record(
                actor: $"admin_user:{user.Email}",
                action: "auth.mfa_challenge_issued",
                resourceType: "AdminUser",
                resourceId: user.Id.ToString("D"),
                outcome: "success",
                utcNow: now,
                correlationId: _correlationContext.CorrelationId,
                details: "Password verified; awaiting second-factor verification"));

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new AuthSessionResult(
                string.Empty,
                DateTimeOffset.MinValue,
                string.Empty,
                DateTimeOffset.MinValue,
                ToUserDto(user, mfaOpts),
                RequiresMfa: true,
                MfaChallengeToken: rawChallengeToken,
                ChallengeExpiresAtUtc: challengeExpiry,
                MfaEnrollmentRequired: false);
        }

        if (mfaOpts.EnforceStrictAccess && mfaOpts.IsRoleRequired(user.Role))
        {
            var setupJwt = MintAccessJwt(user, "admin_mfa_setup", TimeSpan.FromMinutes(15), now, out var setupExpiresAtUtc);
            _dbContext.AuditEntries.Add(AuditEntry.Record(
                actor: $"admin_user:{user.Email}",
                action: "auth.mfa_enrollment_required",
                resourceType: "AdminUser",
                resourceId: user.Id.ToString("D"),
                outcome: "success",
                utcNow: now,
                correlationId: _correlationContext.CorrelationId,
                details: $"Role={user.Role};RestrictedToken=admin_mfa_setup"));

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new AuthSessionResult(
                setupJwt,
                setupExpiresAtUtc,
                string.Empty,
                DateTimeOffset.MinValue,
                ToUserDto(user, mfaOpts),
                RequiresMfa: false,
                MfaChallengeToken: null,
                ChallengeExpiresAtUtc: null,
                MfaEnrollmentRequired: true);
        }

        user.RecordSuccessfulLogin(now);

        var session = CreateSessionTokens(user, Guid.NewGuid(), clientIp, now, out var refreshEntity);
        _dbContext.RefreshTokens.Add(refreshEntity);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.login_succeeded",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: $"Role={user.Role}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return session;
    }

    public async Task<AuthSessionResult> VerifyMfaChallengeAsync(
        MfaChallengeVerifyRequest request,
        string? clientIp,
        CancellationToken cancellationToken = default)
    {
        await _mfaVerifyValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var mfaOpts = _mfaOptions.CurrentValue;
        var challengeHash = _tokenService.HashToken(request.ChallengeToken.Trim());

        var challenge = await _dbContext.MfaChallenges
            .FirstOrDefaultAsync(c => c.TokenHash == challengeHash, cancellationToken);

        if (challenge is null || !challenge.IsUsable(now, mfaOpts.MaxChallengeFailedAttempts))
        {
            throw new UnauthorizedException(
                "invalid_mfa_challenge",
                "MFA verification challenge is invalid, locked, or expired.");
        }

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == challenge.UserId, cancellationToken);

        if (user is null || !user.IsActive || !user.MfaEnabled || string.IsNullOrWhiteSpace(user.EncryptedMfaSecret))
        {
            challenge.MarkConsumed(now);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedException("invalid_mfa_challenge", "MFA verification challenge is unavailable.");
        }

        if (user.IsLockedOut(now))
        {
            throw new UnauthorizedException(
                "account_locked",
                "Authentication temporarily locked due to repeated failed attempts. Retry later.");
        }

        string verificationMethod;
        if (request.IsRecoveryCode)
        {
            var normalized = Rfc6238TotpService.NormalizeRecoveryCode(request.Code);
            var codeHash = _tokenService.HashToken($"{user.Id:D}:{normalized}");

            var matchingCode = await _dbContext.AdminRecoveryCodes
                .FirstOrDefaultAsync(
                    c => c.UserId == user.Id && c.CodeHash == codeHash && c.UsedAtUtc == null,
                    cancellationToken);

            if (matchingCode is null)
            {
                challenge.RecordFailedAttempt(now, mfaOpts.MaxChallengeFailedAttempts);
                _dbContext.AuditEntries.Add(AuditEntry.Record(
                    actor: $"admin_user:{user.Email}",
                    action: "auth.mfa_verify_failed",
                    resourceType: "AdminUser",
                    resourceId: user.Id.ToString("D"),
                    outcome: "failure",
                    utcNow: now,
                    correlationId: _correlationContext.CorrelationId,
                    details: "Method=recovery_code"));
                await _dbContext.SaveChangesAsync(cancellationToken);
                throw new UnauthorizedException("invalid_mfa_code", "Invalid recovery code.");
            }

            matchingCode.MarkUsed(now);
            verificationMethod = "recovery_code";
        }
        else
        {
            var rawSecret = _mfaSecretProtector.Unprotect(user.EncryptedMfaSecret);
            if (!Rfc6238TotpService.VerifyTotp(rawSecret, request.Code, now, mfaOpts.AllowedDriftSteps, out var timeStep) ||
                !user.TryRecordTotpTimeStep(timeStep, now))
            {
                challenge.RecordFailedAttempt(now, mfaOpts.MaxChallengeFailedAttempts);
                _dbContext.AuditEntries.Add(AuditEntry.Record(
                    actor: $"admin_user:{user.Email}",
                    action: "auth.mfa_verify_failed",
                    resourceType: "AdminUser",
                    resourceId: user.Id.ToString("D"),
                    outcome: "failure",
                    utcNow: now,
                    correlationId: _correlationContext.CorrelationId,
                    details: "Method=totp"));
                await _dbContext.SaveChangesAsync(cancellationToken);
                throw new UnauthorizedException("invalid_mfa_code", "Invalid or already used authenticator code.");
            }

            verificationMethod = "totp";
        }

        challenge.MarkConsumed(now);
        user.RecordSuccessfulLogin(now);

        var session = CreateSessionTokens(user, Guid.NewGuid(), clientIp, now, out var refreshEntity);
        _dbContext.RefreshTokens.Add(refreshEntity);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.login_succeeded",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: $"Role={user.Role};MfaVerified=true;Method={verificationMethod}"));

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (verificationMethod == "recovery_code")
        {
            await _securityNotifications.SendMfaSecurityChangeAsync(
                user.Email,
                user.FullName,
                "A one-time MFA recovery code was used to sign in to your Admin account.",
                now,
                cancellationToken);
        }

        return session;
    }

    public async Task<AuthSessionResult> RefreshAsync(
        string rawRefreshToken,
        string? clientIp,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            throw new UnauthorizedException("missing_refresh_token", "Refresh token is required.");
        }

        var now = _clock.UtcNow;
        var tokenHash = _tokenService.HashToken(rawRefreshToken);

        var existing = await _dbContext.RefreshTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (existing is null)
        {
            throw new UnauthorizedException("invalid_refresh_token", "Invalid or expired refresh session.");
        }

        var user = await _dbContext.AdminUsers
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == existing.UserId, cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new UnauthorizedException("invalid_refresh_token", "Account is inactive or unavailable.");
        }

        if (existing.IsRevoked)
        {
            await RevokeTokenFamilyAsync(
                existing.TokenFamilyId,
                user,
                now,
                "refresh_token_reuse_detected",
                cancellationToken);

            throw new UnauthorizedException(
                "refresh_token_reused",
                "Refresh token reuse detected. Session family has been revoked.");
        }

        if (existing.IsExpired(now))
        {
            throw new UnauthorizedException("refresh_token_expired", "Refresh session has expired.");
        }

        var session = CreateSessionTokens(user, existing.TokenFamilyId, clientIp, now, out var newRefreshEntity);

        // Atomic single-use rotation so concurrent refresh requests cannot mint duplicate chains.
        var updatedRows = await _dbContext.RefreshTokens
            .Where(t => t.Id == existing.Id && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.RevokedAtUtc, now)
                    .SetProperty(t => t.ReplacedByTokenId, newRefreshEntity.Id)
                    .SetProperty(t => t.RevocationReason, "rotated"),
                cancellationToken);

        if (updatedRows == 0)
        {
            throw new UnauthorizedException(
                "refresh_token_concurrent_conflict",
                "Refresh token was already consumed. Re-authenticate cleanly.");
        }

        _dbContext.RefreshTokens.Add(newRefreshEntity);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.token_refreshed",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: $"Family={existing.TokenFamilyId:D}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return session;
    }

    public async Task LogoutAsync(
        string? rawRefreshToken,
        Guid? userId,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        if (!string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            var tokenHash = _tokenService.HashToken(rawRefreshToken);
            var token = await _dbContext.RefreshTokens
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

            if (token is not null)
            {
                await _dbContext.RefreshTokens
                    .Where(t => t.TokenFamilyId == token.TokenFamilyId && t.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(
                        s => s
                            .SetProperty(t => t.RevokedAtUtc, now)
                            .SetProperty(t => t.RevocationReason, "logout"),
                        cancellationToken);

                await RecordAuthAuditAsync(
                    token.UserId,
                    userId?.ToString("D") ?? token.UserId.ToString("D"),
                    "auth.logout",
                    "success",
                    now,
                    "Session family revoked on logout",
                    cancellationToken);
                return;
            }
        }

        if (userId.HasValue)
        {
            await _dbContext.RefreshTokens
                .Where(t => t.UserId == userId.Value && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(t => t.RevokedAtUtc, now)
                        .SetProperty(t => t.RevocationReason, "logout"),
                    cancellationToken);

            await RecordAuthAuditAsync(
                userId.Value,
                userId.Value.ToString("D"),
                "auth.logout",
                "success",
                now,
                "All active sessions revoked on logout",
                cancellationToken);
        }
    }

    public async Task<CurrentAdminUserDto> GetCurrentUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.AdminUsers
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        return ToUserDto(user, _mfaOptions.CurrentValue);
    }

    public async Task ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        await _changePasswordValidator.ValidateAndThrowAsync(request, cancellationToken);

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        var (verified, _) = _passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash, user.PasswordSalt);
        if (!verified)
        {
            throw new UnauthorizedException("invalid_current_password", "Current password is incorrect.");
        }

        var now = _clock.UtcNow;
        var (newHash, newSalt) = _passwordHasher.HashPassword(request.NewPassword);
        user.UpdatePassword(newHash, newSalt, now, clearMustChange: true);

        await _dbContext.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(t => t.RevokedAtUtc, now)
                    .SetProperty(t => t.RevocationReason, "password_changed"),
                cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.password_changed",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _securityNotifications.SendSecurityNotificationAsync(
            user.Email,
            user.FullName,
            "Admin Account Password Changed",
            "Your Payment Gateway administrative password was changed and active sessions were revoked.",
            now,
            cancellationToken);
    }

    public async Task RequestPasswordResetAsync(
        ForgotPasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        await _forgotPasswordValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var normalizedEmail = request.Email.Trim().ToUpperInvariant();
        var user = await _dbContext.AdminUsers
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (user is null || !user.IsActive)
        {
            // Return identically without revealing account existence or status
            return;
        }

        var rawToken = _tokenService.GenerateToken(32);
        var tokenHash = _tokenService.HashToken(rawToken);
        var expiryMinutes = Math.Clamp(_emailOptions.CurrentValue.PasswordResetTokenExpiryMinutes, 5, 120);
        var expiresAtUtc = now.AddMinutes(expiryMinutes);

        // Invalidate older unused reset tokens for cleanliness
        await _dbContext.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.UsedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAtUtc, now), cancellationToken);

        var resetEntity = PasswordResetToken.Create(user.Id, tokenHash, now, expiresAtUtc);
        _dbContext.PasswordResetTokens.Add(resetEntity);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.password_reset_requested",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _resetDispatcher.DispatchResetTokenAsync(user.Email, user.FullName, rawToken, expiresAtUtc, cancellationToken);
    }

    public async Task ResetPasswordAsync(
        ResetPasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        await _resetPasswordValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var tokenHash = _tokenService.HashToken(request.Token);

        var resetToken = await _dbContext.PasswordResetTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (resetToken is null || !resetToken.IsUsable(now))
        {
            throw new UnauthorizedException("invalid_reset_token", "Password reset token is invalid or has expired.");
        }

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == resetToken.UserId, cancellationToken)
            ?? throw new UnauthorizedException("invalid_reset_token", "Password reset token is invalid or has expired.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("invalid_reset_token", "Account is inactive.");
        }

        var (newHash, newSalt) = _passwordHasher.HashPassword(request.NewPassword);
        user.UpdatePassword(newHash, newSalt, now, clearMustChange: true);
        resetToken.MarkUsed(now);

        await _dbContext.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(t => t.RevokedAtUtc, now)
                    .SetProperty(t => t.RevocationReason, "password_reset"),
                cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.password_reset_completed",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _securityNotifications.SendSecurityNotificationAsync(
            user.Email,
            user.FullName,
            "Admin Password Reset Completed",
            "Your Payment Gateway password reset was completed and all prior refresh sessions were revoked.",
            now,
            cancellationToken);
    }

    private AuthSessionResult CreateSessionTokens(
        AdminUser user,
        Guid tokenFamilyId,
        string? clientIp,
        DateTimeOffset now,
        out RefreshToken refreshEntity)
    {
        var jwtConfig = _jwtOptions.CurrentValue;
        var accessLifetime = TimeSpan.FromMinutes(Math.Clamp(jwtConfig.AccessTokenLifetimeMinutes, 1, 120));
        var jwt = MintAccessJwt(user, "admin_access", accessLifetime, now, out var expiresAtUtc);

        var refreshLifetime = TimeSpan.FromDays(Math.Clamp(jwtConfig.RefreshTokenLifetimeDays, 1, 90));
        var refreshExpiresAtUtc = now.Add(refreshLifetime);
        var rawRefreshToken = _tokenService.GenerateToken(48);
        var refreshHash = _tokenService.HashToken(rawRefreshToken);

        refreshEntity = RefreshToken.Issue(
            user.Id,
            tokenFamilyId,
            refreshHash,
            now,
            refreshExpiresAtUtc,
            clientIp);

        return new AuthSessionResult(
            jwt,
            expiresAtUtc,
            rawRefreshToken,
            refreshExpiresAtUtc,
            ToUserDto(user, _mfaOptions.CurrentValue));
    }

    private string MintAccessJwt(
        AdminUser user,
        string tokenType,
        TimeSpan lifetime,
        DateTimeOffset now,
        out DateTimeOffset expiresAtUtc)
    {
        var jwtConfig = _jwtOptions.CurrentValue;
        var signingKey = jwtConfig.SigningKey;
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey is missing or shorter than 32 bytes. Configure it via environment variables or user secrets.");
        }

        expiresAtUtc = now.Add(lifetime);

        var permissions = tokenType == "admin_access"
            ? AdminPermissions.ForRole(user.Role)
            : Array.Empty<string>();

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString("D")),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new("name", $"admin_user:{user.Email}"),
            new("full_name", user.FullName),
            new("role", user.Role.ToString()),
            new("token_type", tokenType),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        foreach (var permission in permissions)
        {
            claims.Add(new Claim("permission", permission));
        }

        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = jwtConfig.Issuer,
            Audience = jwtConfig.Audience,
            NotBefore = now.UtcDateTime,
            Expires = expiresAtUtc.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            SigningCredentials = credentials
        };

        var handler = new JsonWebTokenHandler();
        return handler.CreateToken(descriptor);
    }

    private async Task RevokeTokenFamilyAsync(
        Guid tokenFamilyId,
        AdminUser user,
        DateTimeOffset now,
        string reason,
        CancellationToken cancellationToken)
    {
        await _dbContext.RefreshTokens
            .Where(t => t.TokenFamilyId == tokenFamilyId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(t => t.RevokedAtUtc, now)
                    .SetProperty(t => t.RevocationReason, reason),
                cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.refresh_token_reuse_detected",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "failure",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: $"Family={tokenFamilyId:D};Reason={reason}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task RecordAuthAuditAsync(
        Guid? userId,
        string actorSuffix,
        string action,
        string outcome,
        DateTimeOffset utcNow,
        string details,
        CancellationToken cancellationToken)
    {
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{actorSuffix}",
            action: action,
            resourceType: "AdminUser",
            resourceId: userId?.ToString("D") ?? "unknown",
            outcome: outcome,
            utcNow: utcNow,
            correlationId: _correlationContext.CorrelationId,
            details: details));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static CurrentAdminUserDto ToUserDto(AdminUser user, MfaOptions mfaOptions) =>
        new(
            user.Id,
            user.FullName,
            user.Email,
            user.Role.ToString(),
            AdminPermissions.ForRole(user.Role),
            user.MustChangePassword,
            user.IsActive,
            user.LastLoginAtUtc,
            user.MfaEnabled,
            mfaOptions.IsRoleRequired(user.Role));
}

using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Manages TOTP MFA enrollment, confirmation, recovery codes, reauthenticated disabling, and SuperAdmin recovery reset.
/// Never stores plaintext MFA secrets or raw recovery codes in database or logs.
/// </summary>
public sealed class AdminMfaService : IAdminMfaService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly MfaSecretProtector _secretProtector;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IOpaqueTokenService _tokenService;
    private readonly ISecurityNotificationService _notifications;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IOptionsMonitor<MfaOptions> _mfaOptions;
    private readonly IValidator<ConfirmMfaEnrollmentRequest> _confirmValidator;
    private readonly IValidator<MfaReauthActionRequest> _reauthValidator;
    private readonly IValidator<AdminResetUserMfaRequest> _adminResetValidator;

    public AdminMfaService(
        PaymentGatewayDbContext dbContext,
        MfaSecretProtector secretProtector,
        IPasswordHasher passwordHasher,
        IOpaqueTokenService tokenService,
        ISecurityNotificationService notifications,
        IClock clock,
        ICorrelationContext correlationContext,
        IOptionsMonitor<MfaOptions> mfaOptions,
        IValidator<ConfirmMfaEnrollmentRequest> confirmValidator,
        IValidator<MfaReauthActionRequest> reauthValidator,
        IValidator<AdminResetUserMfaRequest> adminResetValidator)
    {
        _dbContext = dbContext;
        _secretProtector = secretProtector;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _notifications = notifications;
        _clock = clock;
        _correlationContext = correlationContext;
        _mfaOptions = mfaOptions;
        _confirmValidator = confirmValidator;
        _reauthValidator = reauthValidator;
        _adminResetValidator = adminResetValidator;
    }

    public async Task<MfaStatusDto> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.AdminUsers
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        var now = _clock.UtcNow;
        var hasPending = !user.MfaEnabled &&
                         !string.IsNullOrWhiteSpace(user.PendingEncryptedMfaSecret) &&
                         user.PendingMfaExpiresAtUtc.HasValue &&
                         user.PendingMfaExpiresAtUtc.Value > now;

        var remainingRecovery = await _dbContext.AdminRecoveryCodes
            .AsNoTracking()
            .CountAsync(c => c.UserId == user.Id && c.UsedAtUtc == null, cancellationToken);

        return new MfaStatusDto(
            MfaEnabled: user.MfaEnabled,
            MfaRequiredForRole: _mfaOptions.CurrentValue.IsRoleRequired(user.Role),
            HasPendingEnrollment: hasPending,
            PendingEnrollmentExpiresAtUtc: hasPending ? user.PendingMfaExpiresAtUtc : null,
            RemainingRecoveryCodesCount: remainingRecovery,
            MfaEnabledAtUtc: user.MfaEnabledAtUtc);
    }

    public async Task<MfaEnrollmentSetupDto> BeginEnrollmentAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        var now = _clock.UtcNow;
        var opts = _mfaOptions.CurrentValue;
        var rawSecret = Rfc6238TotpService.GenerateBase32Secret();
        var encryptedSecret = _secretProtector.Protect(rawSecret);
        var expiresAtUtc = now.AddMinutes(Math.Clamp(opts.PendingEnrollmentExpiryMinutes, 2, 60));

        user.BeginMfaEnrollment(encryptedSecret, expiresAtUtc, now);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.mfa_enrollment_initiated",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        var uri = Rfc6238TotpService.BuildProvisioningUri(opts.Issuer, user.Email, rawSecret);
        return new MfaEnrollmentSetupDto(rawSecret, uri, opts.Issuer, user.Email, expiresAtUtc);
    }

    public async Task<MfaRecoveryCodesResponseDto> ConfirmEnrollmentAsync(
        Guid userId,
        ConfirmMfaEnrollmentRequest request,
        CancellationToken cancellationToken = default)
    {
        await _confirmValidator.ValidateAndThrowAsync(request, cancellationToken);

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        if (user.MfaEnabled)
        {
            throw new DomainException("mfa_already_enabled", "MFA is already enabled for this account.");
        }

        var now = _clock.UtcNow;
        if (string.IsNullOrWhiteSpace(user.PendingEncryptedMfaSecret) ||
            !user.PendingMfaExpiresAtUtc.HasValue ||
            user.PendingMfaExpiresAtUtc.Value <= now)
        {
            throw new DomainException("mfa_enrollment_expired", "Pending MFA enrollment has expired or was not initiated.");
        }

        var rawSecret = _secretProtector.Unprotect(user.PendingEncryptedMfaSecret);
        var opts = _mfaOptions.CurrentValue;

        if (!Rfc6238TotpService.VerifyTotp(rawSecret, request.Code, now, opts.AllowedDriftSteps, out var timeStep))
        {
            _dbContext.AuditEntries.Add(AuditEntry.Record(
                actor: $"admin_user:{user.Email}",
                action: "auth.mfa_enrollment_failed",
                resourceType: "AdminUser",
                resourceId: user.Id.ToString("D"),
                outcome: "failure",
                utcNow: now,
                correlationId: _correlationContext.CorrelationId,
                details: "Invalid TOTP verification code"));
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw new DomainException("invalid_totp_code", "Invalid 6-digit authenticator verification code.");
        }

        user.CompleteMfaEnrollment(timeStep, now);
        var rawRecoveryCodes = await ReplaceRecoveryCodesAsync(user.Id, Math.Clamp(opts.RecoveryCodeCount, 6, 16), now, cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.mfa_enrolled",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _notifications.SendMfaEnrollmentNotificationAsync(user.Email, user.FullName, now, cancellationToken);

        return new MfaRecoveryCodesResponseDto(MfaEnabled: true, RecoveryCodes: rawRecoveryCodes);
    }

    public async Task<MfaRecoveryCodesResponseDto> RegenerateRecoveryCodesAsync(
        Guid userId,
        MfaReauthActionRequest request,
        CancellationToken cancellationToken = default)
    {
        await _reauthValidator.ValidateAndThrowAsync(request, cancellationToken);

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        if (!user.MfaEnabled || string.IsNullOrWhiteSpace(user.EncryptedMfaSecret))
        {
            throw new DomainException("mfa_not_enabled", "MFA must be enabled before regenerating recovery codes.");
        }

        var now = _clock.UtcNow;
        await VerifyPasswordAndTotpForSensitiveActionAsync(user, request.CurrentPassword, request.Code, isRecoveryAllowed: false, now, cancellationToken);

        var count = Math.Clamp(_mfaOptions.CurrentValue.RecoveryCodeCount, 6, 16);
        var rawRecoveryCodes = await ReplaceRecoveryCodesAsync(user.Id, count, now, cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.mfa_recovery_codes_regenerated",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _notifications.SendMfaSecurityChangeAsync(
            user.Email,
            user.FullName,
            "Your MFA recovery codes were regenerated. All previously generated codes are now invalid.",
            now,
            cancellationToken);

        return new MfaRecoveryCodesResponseDto(MfaEnabled: true, RecoveryCodes: rawRecoveryCodes);
    }

    public async Task DisableMfaAsync(
        Guid userId,
        MfaReauthActionRequest request,
        CancellationToken cancellationToken = default)
    {
        await _reauthValidator.ValidateAndThrowAsync(request, cancellationToken);

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", "Admin user was not found.");

        if (!user.IsActive)
        {
            throw new UnauthorizedException("user_inactive", "Admin account is inactive.");
        }

        if (!user.MfaEnabled || string.IsNullOrWhiteSpace(user.EncryptedMfaSecret))
        {
            throw new DomainException("mfa_not_enabled", "MFA is not enabled on this account.");
        }

        var opts = _mfaOptions.CurrentValue;
        if (opts.EnforceStrictAccess && opts.IsRoleRequired(user.Role))
        {
            throw new ForbiddenException(
                "mfa_required_for_role",
                $"Multi-factor authentication is mandatory for role '{user.Role}' and cannot be disabled by self-service.");
        }

        var now = _clock.UtcNow;
        await VerifyPasswordAndTotpForSensitiveActionAsync(
            user,
            request.CurrentPassword,
            request.Code,
            isRecoveryAllowed: request.IsRecoveryCode,
            now,
            cancellationToken);

        user.DisableMfa(now);
        await InvalidateRecoveryCodesAndSessionsAsync(user.Id, "mfa_disabled", now, cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"admin_user:{user.Email}",
            action: "auth.mfa_disabled",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _notifications.SendMfaSecurityChangeAsync(
            user.Email,
            user.FullName,
            "TOTP Multi-Factor Authentication has been disabled on your account.",
            now,
            cancellationToken);
    }

    public async Task ResetUserMfaAsync(
        Guid targetUserId,
        Guid actingUserId,
        string actorName,
        AdminResetUserMfaRequest request,
        CancellationToken cancellationToken = default)
    {
        await _adminResetValidator.ValidateAndThrowAsync(request, cancellationToken);

        var actingUser = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == actingUserId, cancellationToken)
            ?? throw new UnauthorizedException("invalid_acting_admin", "Acting SuperAdmin account could not be verified.");

        if (!actingUser.IsActive || actingUser.Role != AdminRole.SuperAdmin)
        {
            throw new ForbiddenException("superadmin_required", "Only an active SuperAdmin may reset another user's MFA.");
        }

        var now = _clock.UtcNow;
        await VerifyPasswordAndTotpForSensitiveActionAsync(
            actingUser,
            request.CurrentPassword,
            request.TotpCode,
            isRecoveryAllowed: false,
            now,
            cancellationToken,
            requireMfaIfEnabled: true);

        var target = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == targetUserId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", $"Admin user '{targetUserId:D}' was not found.");

        target.DisableMfa(now);
        await InvalidateRecoveryCodesAndSessionsAsync(target.Id, "admin_mfa_reset", now, cancellationToken);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: string.IsNullOrWhiteSpace(actorName) ? $"admin_user:{actingUser.Email}" : actorName.Trim(),
            action: "admin_user.mfa_reset",
            resourceType: "AdminUser",
            resourceId: target.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: string.IsNullOrWhiteSpace(request.Reason) ? $"Target={target.Email}" : $"Target={target.Email};Reason={request.Reason.Trim()}"));

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _notifications.SendMfaSecurityChangeAsync(
            target.Email,
            target.FullName,
            "An authorized SuperAdmin reset MFA configuration on your account and revoked active sessions. Re-enroll MFA upon your next sign-in.",
            now,
            cancellationToken);
    }

    private async Task VerifyPasswordAndTotpForSensitiveActionAsync(
        AdminUser user,
        string currentPassword,
        string? code,
        bool isRecoveryAllowed,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        bool requireMfaIfEnabled = true)
    {
        var (pwdVerified, _) = _passwordHasher.VerifyPassword(currentPassword, user.PasswordHash, user.PasswordSalt);
        if (!pwdVerified)
        {
            throw new UnauthorizedException("invalid_current_password", "Current password verification failed.");
        }

        if (!user.MfaEnabled || string.IsNullOrWhiteSpace(user.EncryptedMfaSecret))
        {
            if (requireMfaIfEnabled)
            {
                return;
            }
            throw new DomainException("mfa_not_enabled", "MFA is not enabled.");
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new UnauthorizedException("mfa_code_required", "A current MFA verification code is required.");
        }

        if (isRecoveryAllowed)
        {
            var normalized = Rfc6238TotpService.NormalizeRecoveryCode(code);
            var codeHash = _tokenService.HashToken($"{user.Id:D}:{normalized}");
            var recovery = await _dbContext.AdminRecoveryCodes
                .FirstOrDefaultAsync(c => c.UserId == user.Id && c.CodeHash == codeHash && c.UsedAtUtc == null, cancellationToken);

            if (recovery is null)
            {
                throw new UnauthorizedException("invalid_mfa_code", "Invalid or already used recovery code.");
            }

            recovery.MarkUsed(now);
            return;
        }

        var rawSecret = _secretProtector.Unprotect(user.EncryptedMfaSecret);
        if (!Rfc6238TotpService.VerifyTotp(rawSecret, code, now, _mfaOptions.CurrentValue.AllowedDriftSteps, out var step) ||
            !user.TryRecordTotpTimeStep(step, now))
        {
            throw new UnauthorizedException("invalid_mfa_code", "Invalid or replayed authenticator verification code.");
        }
    }

    private async Task<IReadOnlyCollection<string>> ReplaceRecoveryCodesAsync(
        Guid userId,
        int count,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await _dbContext.AdminRecoveryCodes
            .Where(c => c.UserId == userId && c.UsedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAtUtc, now), cancellationToken);

        var rawCodes = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var rawCode = Rfc6238TotpService.GenerateRecoveryCode();
            var normalized = Rfc6238TotpService.NormalizeRecoveryCode(rawCode);
            var codeHash = _tokenService.HashToken($"{userId:D}:{normalized}");

            rawCodes.Add(rawCode);
            _dbContext.AdminRecoveryCodes.Add(AdminRecoveryCode.Create(userId, codeHash, now));
        }

        return rawCodes;
    }

    private async Task InvalidateRecoveryCodesAndSessionsAsync(
        Guid userId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await _dbContext.AdminRecoveryCodes
            .Where(c => c.UserId == userId && c.UsedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAtUtc, now), cancellationToken);

        await _dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(t => t.RevokedAtUtc, now)
                    .SetProperty(t => t.RevocationReason, reason),
                cancellationToken);

        await _dbContext.MfaChallenges
            .Where(c => c.UserId == userId && c.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAtUtc, now), cancellationToken);
    }
}

using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Application.DTOs;

public static class AdminPermissions
{
    public const string AdminUsersManage = "admin_users:manage";
    public const string MerchantsRead = "merchants:read";
    public const string MerchantsWrite = "merchants:write";
    public const string CredentialsRead = "credentials:read";
    public const string CredentialsWrite = "credentials:write";
    public const string PaymentsRead = "payments:read";
    public const string RefundsRead = "refunds:read";
    public const string RefundsWrite = "refunds:write";
    public const string WebhooksRead = "webhooks:read";
    public const string WebhooksWrite = "webhooks:write";
    public const string WebhooksRetry = "webhooks:retry";
    public const string MonitoringRead = "monitoring:read";

    public static IReadOnlyCollection<string> ForRole(AdminRole role) => role switch
    {
        AdminRole.SuperAdmin =>
        [
            AdminUsersManage,
            MerchantsRead, MerchantsWrite,
            CredentialsRead, CredentialsWrite,
            PaymentsRead,
            RefundsRead, RefundsWrite,
            WebhooksRead, WebhooksWrite, WebhooksRetry,
            MonitoringRead
        ],
        AdminRole.Admin =>
        [
            MerchantsRead, MerchantsWrite,
            CredentialsRead, CredentialsWrite,
            PaymentsRead,
            RefundsRead, RefundsWrite,
            WebhooksRead, WebhooksWrite, WebhooksRetry,
            MonitoringRead
        ],
        AdminRole.Support =>
        [
            MerchantsRead,
            CredentialsRead,
            PaymentsRead,
            RefundsRead,
            WebhooksRead, WebhooksRetry,
            MonitoringRead
        ],
        AdminRole.ReadOnly =>
        [
            MerchantsRead,
            CredentialsRead,
            PaymentsRead,
            RefundsRead,
            WebhooksRead,
            MonitoringRead
        ],
        _ => []
    };
}

public sealed record LoginRequest(string Email, string Password);

public sealed record RefreshRequest(string? RefreshToken = null);

public sealed record LogoutRequest(string? RefreshToken = null);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record ForgotPasswordRequest(string Email);

public sealed record ResetPasswordRequest(string Token, string NewPassword);

public sealed record CurrentAdminUserDto(
    Guid Id,
    string FullName,
    string Email,
    string Role,
    IReadOnlyCollection<string> Permissions,
    bool MustChangePassword,
    bool IsActive,
    DateTimeOffset? LastLoginAtUtc,
    bool MfaEnabled = false,
    bool MfaRequired = false);

/// <summary>
/// Internal authentication result including raw refresh token for HttpOnly cookie issuance only.
/// Never serialize this record directly into HTTP responses or logs.
/// </summary>
public sealed record AuthSessionResult(
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAtUtc,
    CurrentAdminUserDto User,
    bool RequiresMfa = false,
    string? MfaChallengeToken = null,
    DateTimeOffset? ChallengeExpiresAtUtc = null,
    bool MfaEnrollmentRequired = false);

public sealed record AuthLoginResponseDto(
    string? AccessToken,
    DateTimeOffset? ExpiresAtUtc,
    string? CsrfToken,
    CurrentAdminUserDto User,
    bool RequiresMfa = false,
    string? MfaChallengeToken = null,
    DateTimeOffset? ChallengeExpiresAtUtc = null,
    bool MfaEnrollmentRequired = false);

public sealed record AuthMessageResponseDto(string Message);

public sealed record AdminUserSummaryDto(
    Guid Id,
    string FullName,
    string Email,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? LastLoginAtUtc,
    bool MfaEnabled = false);

public sealed record MfaChallengeVerifyRequest(
    string ChallengeToken,
    string Code,
    bool IsRecoveryCode = false);

public sealed record MfaStatusDto(
    bool MfaEnabled,
    bool MfaRequiredForRole,
    bool HasPendingEnrollment,
    DateTimeOffset? PendingEnrollmentExpiresAtUtc,
    int RemainingRecoveryCodesCount,
    DateTimeOffset? MfaEnabledAtUtc);

public sealed record MfaEnrollmentSetupDto(
    string ManualEntryKey,
    string ProvisioningUri,
    string Issuer,
    string AccountEmail,
    DateTimeOffset ExpiresAtUtc);

public sealed record ConfirmMfaEnrollmentRequest(string Code);

public sealed record MfaRecoveryCodesResponseDto(
    bool MfaEnabled,
    IReadOnlyCollection<string> RecoveryCodes);

public sealed record MfaReauthActionRequest(
    string CurrentPassword,
    string Code,
    bool IsRecoveryCode = false);

public sealed record AdminResetUserMfaRequest(
    string CurrentPassword,
    string? TotpCode = null,
    string? Reason = null);

public sealed record CreateAdminUserRequest(
    string FullName,
    string Email,
    string Password,
    string Role,
    bool MustChangePassword = true);

public sealed record UpdateAdminUserRoleRequest(string Role);

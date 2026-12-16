using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

public interface IPasswordHasher
{
    (string Hash, string Salt) HashPassword(string plaintextPassword);

    (bool Verified, bool RehashNeeded) VerifyPassword(string plaintextPassword, string storedHash, string storedSalt);

    void VerifyDummy(string plaintextPassword);
}

public interface IOpaqueTokenService
{
    string GenerateToken(int byteLength = 32);

    string HashToken(string rawToken);
}

public interface IPasswordResetDispatcher
{
    Task DispatchResetTokenAsync(
        string email,
        string fullName,
        string resetToken,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default);
}

public interface IAdminAuthService
{
    Task<AuthSessionResult> LoginAsync(
        LoginRequest request,
        string? clientIp,
        CancellationToken cancellationToken = default);

    Task<AuthSessionResult> VerifyMfaChallengeAsync(
        MfaChallengeVerifyRequest request,
        string? clientIp,
        CancellationToken cancellationToken = default);

    Task<AuthSessionResult> RefreshAsync(
        string rawRefreshToken,
        string? clientIp,
        CancellationToken cancellationToken = default);

    Task LogoutAsync(
        string? rawRefreshToken,
        Guid? userId,
        CancellationToken cancellationToken = default);

    Task<CurrentAdminUserDto> GetCurrentUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    Task ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request,
        CancellationToken cancellationToken = default);

    Task RequestPasswordResetAsync(
        ForgotPasswordRequest request,
        CancellationToken cancellationToken = default);

    Task ResetPasswordAsync(
        ResetPasswordRequest request,
        CancellationToken cancellationToken = default);
}

public interface IAdminUserService
{
    Task<IReadOnlyCollection<AdminUserSummaryDto>> ListUsersAsync(
        CancellationToken cancellationToken = default);

    Task<AdminUserSummaryDto> CreateUserAsync(
        CreateAdminUserRequest request,
        string actor,
        bool isBootstrapOnly = false,
        CancellationToken cancellationToken = default);

    Task<AdminUserSummaryDto> UpdateRoleAsync(
        Guid userId,
        UpdateAdminUserRoleRequest request,
        string actor,
        Guid? actingUserId,
        CancellationToken cancellationToken = default);

    Task<AdminUserSummaryDto> SetActiveStatusAsync(
        Guid userId,
        bool isActive,
        string actor,
        Guid? actingUserId,
        CancellationToken cancellationToken = default);
}

public interface IAdminMfaService
{
    Task<MfaStatusDto> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<MfaEnrollmentSetupDto> BeginEnrollmentAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<MfaRecoveryCodesResponseDto> ConfirmEnrollmentAsync(
        Guid userId,
        ConfirmMfaEnrollmentRequest request,
        CancellationToken cancellationToken = default);

    Task<MfaRecoveryCodesResponseDto> RegenerateRecoveryCodesAsync(
        Guid userId,
        MfaReauthActionRequest request,
        CancellationToken cancellationToken = default);

    Task DisableMfaAsync(
        Guid userId,
        MfaReauthActionRequest request,
        CancellationToken cancellationToken = default);

    Task ResetUserMfaAsync(
        Guid targetUserId,
        Guid actingUserId,
        string actorName,
        AdminResetUserMfaRequest request,
        CancellationToken cancellationToken = default);
}

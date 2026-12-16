using Microsoft.Extensions.Logging;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Safe default password reset dispatcher. Logs only sanitized delivery status (never logs reset tokens).
/// Replace with an authenticated email/notification provider before production deployment.
/// </summary>
public sealed class LoggingPasswordResetDispatcher : IPasswordResetDispatcher
{
    private readonly ILogger<LoggingPasswordResetDispatcher> _logger;

    public LoggingPasswordResetDispatcher(ILogger<LoggingPasswordResetDispatcher> logger)
    {
        _logger = logger;
    }

    public Task DispatchResetTokenAsync(
        string email,
        string fullName,
        string resetToken,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Password reset token issued for admin account {Email} expiring at {ExpiresAtUtc}. Token value suppressed from logs.",
            email,
            expiresAtUtc);

        return Task.CompletedTask;
    }
}

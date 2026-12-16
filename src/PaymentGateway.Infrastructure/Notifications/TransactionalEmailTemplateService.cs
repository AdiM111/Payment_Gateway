using System.Net;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Notifications;

/// <summary>
/// Builds responsive, HTML-encoded, plain-text-paired transactional emails without hardcoded domains or secrets.
/// </summary>
public sealed class TransactionalEmailTemplateService : ITransactionalEmailTemplateService
{
    private readonly IOptionsMonitor<EmailOptions> _options;

    public TransactionalEmailTemplateService(IOptionsMonitor<EmailOptions> options)
    {
        _options = options;
    }

    public EmailMessage BuildPasswordResetEmail(
        string email,
        string fullName,
        string resetToken,
        DateTimeOffset expiresAtUtc)
    {
        var resetUrl = BuildSafeActionUrl("/reset-password", resetToken);
        var encodedName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "Administrator" : fullName.Trim());
        var encodedUrl = WebUtility.HtmlEncode(resetUrl);
        var expiryDisplay = expiresAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");

        var html = WrapLayout(
            "Password Reset Request",
            $"""
            <p>Hello {encodedName},</p>
            <p>A password reset was requested for your Payment Gateway Console administrator account.</p>
            <p>This link expires at <strong>{WebUtility.HtmlEncode(expiryDisplay)}</strong> and can be used only once:</p>
            <p style="margin:24px 0;"><a href="{encodedUrl}" style="background:#0f172a;color:#ffffff;padding:12px 20px;border-radius:6px;text-decoration:none;display:inline-block;font-weight:600;">Reset Password</a></p>
            <p style="font-size:13px;color:#475569;">If you did not request this change, you can ignore this email; your current password and MFA remain active.</p>
            """);

        var text = $"""
            Hello {fullName},

            A password reset was requested for your Payment Gateway Console administrator account.
            Open the single-use link below before {expiryDisplay}:
            {resetUrl}

            If you did not request this change, ignore this message.
            """;

        return new EmailMessage(
            email.Trim(),
            fullName.Trim(),
            "Payment Gateway: Password Reset Request",
            html,
            text,
            "PasswordReset");
    }

    public EmailMessage BuildEmailVerificationEmail(
        string email,
        string fullName,
        string verificationToken,
        DateTimeOffset expiresAtUtc)
    {
        var verifyUrl = BuildSafeActionUrl("/verify-email", verificationToken);
        var encodedName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "Administrator" : fullName.Trim());
        var encodedUrl = WebUtility.HtmlEncode(verifyUrl);
        var expiryDisplay = expiresAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");

        var html = WrapLayout(
            "Verify Email Address",
            $"""
            <p>Hello {encodedName},</p>
            <p>Confirm your Payment Gateway administrator email address before <strong>{WebUtility.HtmlEncode(expiryDisplay)}</strong>:</p>
            <p style="margin:24px 0;"><a href="{encodedUrl}" style="background:#0f172a;color:#ffffff;padding:12px 20px;border-radius:6px;text-decoration:none;display:inline-block;font-weight:600;">Verify Email</a></p>
            """);

        var text = $"""
            Hello {fullName},

            Confirm your administrator email address before {expiryDisplay}:
            {verifyUrl}
            """;

        return new EmailMessage(
            email.Trim(),
            fullName.Trim(),
            "Payment Gateway: Verify Email Address",
            html,
            text,
            "EmailVerification");
    }

    public EmailMessage BuildSecurityNotificationEmail(
        string email,
        string fullName,
        string eventTitle,
        string summary,
        DateTimeOffset occurredAtUtc)
    {
        var encodedName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "Administrator" : fullName.Trim());
        var encodedTitle = WebUtility.HtmlEncode(eventTitle);
        var encodedSummary = WebUtility.HtmlEncode(summary);
        var timestamp = occurredAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");

        var html = WrapLayout(
            encodedTitle,
            $"""
            <p>Hello {encodedName},</p>
            <p>{encodedSummary}</p>
            <p style="font-size:13px;color:#475569;"><strong>Time:</strong> {WebUtility.HtmlEncode(timestamp)}</p>
            <p style="font-size:13px;color:#475569;">If you did not authorize this action, contact a SuperAdmin immediately and revoke active sessions.</p>
            """);

        var text = $"""
            Hello {fullName},

            {eventTitle}
            {summary}
            Time: {timestamp}

            If you did not authorize this action, contact a SuperAdmin immediately.
            """;

        return new EmailMessage(
            email.Trim(),
            fullName.Trim(),
            $"Payment Gateway Security Alert: {eventTitle}",
            html,
            text,
            "AdminSecurityNotification");
    }

    public EmailMessage BuildMfaEnrollmentNotificationEmail(
        string email,
        string fullName,
        DateTimeOffset occurredAtUtc)
    {
        var timestamp = occurredAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
        var encodedName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "Administrator" : fullName.Trim());

        var html = WrapLayout(
            "Multi-Factor Authentication Enabled",
            $"""
            <p>Hello {encodedName},</p>
            <p>TOTP Multi-Factor Authentication (MFA) is now enabled on your administrator account ({WebUtility.HtmlEncode(timestamp)}).</p>
            <p style="font-size:13px;color:#475569;">Keep your recovery codes stored securely offline. Future sign-ins require a TOTP verification code.</p>
            """);

        var text = $"""
            Hello {fullName},

            TOTP Multi-Factor Authentication (MFA) is now enabled on your administrator account ({timestamp}).
            Keep your single-use recovery codes stored securely offline.
            """;

        return new EmailMessage(
            email.Trim(),
            fullName.Trim(),
            "Payment Gateway: Multi-Factor Authentication Enabled",
            html,
            text,
            "MfaEnrollment");
    }

    public EmailMessage BuildMfaSecurityChangeEmail(
        string email,
        string fullName,
        string changeDescription,
        DateTimeOffset occurredAtUtc)
    {
        var timestamp = occurredAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
        var encodedName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "Administrator" : fullName.Trim());
        var encodedDesc = WebUtility.HtmlEncode(changeDescription);

        var html = WrapLayout(
            "MFA Security Configuration Changed",
            $"""
            <p>Hello {encodedName},</p>
            <p>{encodedDesc}</p>
            <p style="font-size:13px;color:#475569;"><strong>Time:</strong> {WebUtility.HtmlEncode(timestamp)}</p>
            <p style="font-size:13px;color:#475569;">If you did not authorize this MFA update, escalate immediately to a SuperAdmin.</p>
            """);

        var text = $"""
            Hello {fullName},

            {changeDescription}
            Time: {timestamp}

            If you did not authorize this MFA update, escalate immediately to a SuperAdmin.
            """;

        return new EmailMessage(
            email.Trim(),
            fullName.Trim(),
            "Payment Gateway: MFA Security Change Notice",
            html,
            text,
            "MfaSecurityChange");
    }

    private string BuildSafeActionUrl(string relativePath, string rawToken)
    {
        var baseUrl = _options.CurrentValue.PublicBaseUrl?.Trim().TrimEnd('/') ?? string.Empty;
        var encodedToken = Uri.EscapeDataString(rawToken);
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
        {
            return $"{relativePath}?token={encodedToken}";
        }

        return $"{baseUrl}{relativePath}?token={encodedToken}";
    }

    private static string WrapLayout(string heading, string bodyHtml) =>
        $"""
        <!DOCTYPE html>
        <html lang="en">
        <body style="margin:0;padding:24px;background:#f8fafc;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;color:#0f172a;">
          <div style="max-width:560px;margin:0 auto;background:#ffffff;border:1px solid #e2e8f0;border-radius:10px;padding:28px;">
            <h2 style="margin:0 0 16px;font-size:18px;color:#0f172a;">{heading}</h2>
            <div style="font-size:14px;line-height:1.6;">{bodyHtml}</div>
            <hr style="border:none;border-top:1px solid #e2e8f0;margin:24px 0 12px;" />
            <p style="margin:0;font-size:12px;color:#64748b;">Automated Payment Gateway Security Notification</p>
          </div>
        </body>
        </html>
        """;
}

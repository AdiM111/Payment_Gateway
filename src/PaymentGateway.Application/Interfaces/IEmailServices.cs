namespace PaymentGateway.Application.Interfaces;

public sealed record EmailMessage(
    string ToEmail,
    string ToName,
    string Subject,
    string HtmlBody,
    string TextBody,
    string TemplateName);

public sealed record EmailSendResult(
    bool Succeeded,
    string Provider,
    string? ProviderMessageId,
    bool IsTransientFailure,
    string? ErrorSummary);

public interface IEmailSender
{
    string ProviderName { get; }

    Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

public interface ITransactionalEmailTemplateService
{
    EmailMessage BuildPasswordResetEmail(string email, string fullName, string resetToken, DateTimeOffset expiresAtUtc);

    EmailMessage BuildSecurityNotificationEmail(string email, string fullName, string eventTitle, string summary, DateTimeOffset occurredAtUtc);

    EmailMessage BuildEmailVerificationEmail(string email, string fullName, string verificationToken, DateTimeOffset expiresAtUtc);

    EmailMessage BuildMfaEnrollmentNotificationEmail(string email, string fullName, DateTimeOffset occurredAtUtc);

    EmailMessage BuildMfaSecurityChangeEmail(string email, string fullName, string changeDescription, DateTimeOffset occurredAtUtc);
}

public interface ISecurityNotificationService
{
    Task SendSecurityNotificationAsync(
        string email,
        string fullName,
        string eventTitle,
        string summary,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken = default);

    Task SendMfaEnrollmentNotificationAsync(
        string email,
        string fullName,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken = default);

    Task SendMfaSecurityChangeAsync(
        string email,
        string fullName,
        string changeDescription,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken = default);
}

using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Tracks transactional email dispatch outcomes without storing sensitive tokens, secrets, or reset URLs.
/// </summary>
public sealed class EmailDeliveryRecord : BaseEntity<Guid>
{
    public string RecipientEmail { get; private set; } = string.Empty;

    public string TemplateName { get; private set; } = string.Empty;

    public string Subject { get; private set; } = string.Empty;

    public string Provider { get; private set; } = string.Empty;

    public string Status { get; private set; } = "Pending";

    public int AttemptCount { get; private set; }

    public string? ProviderMessageId { get; private set; }

    public string? SanitizedError { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? SentAtUtc { get; private set; }

    private EmailDeliveryRecord()
    {
    }

    private EmailDeliveryRecord(
        Guid id,
        string recipientEmail,
        string templateName,
        string subject,
        string provider,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        RecipientEmail = recipientEmail;
        TemplateName = templateName;
        Subject = subject;
        Provider = provider;
        CreatedAtUtc = createdAtUtc;
        Status = "Pending";
    }

    public static EmailDeliveryRecord Create(
        string recipientEmail,
        string templateName,
        string subject,
        string provider,
        DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(recipientEmail))
        {
            throw new DomainException("invalid_recipient_email", "Recipient email is required.");
        }

        if (string.IsNullOrWhiteSpace(templateName))
        {
            throw new DomainException("invalid_template_name", "Template name is required.");
        }

        return new EmailDeliveryRecord(
            Guid.NewGuid(),
            recipientEmail.Trim(),
            templateName.Trim(),
            string.IsNullOrWhiteSpace(subject) ? "Notification" : subject.Trim(),
            string.IsNullOrWhiteSpace(provider) ? "unknown" : provider.Trim(),
            utcNow);
    }

    public void MarkSent(string? providerMessageId, int attemptCount, DateTimeOffset utcNow)
    {
        Status = "Sent";
        AttemptCount = Math.Max(1, attemptCount);
        ProviderMessageId = string.IsNullOrWhiteSpace(providerMessageId) ? null : providerMessageId.Trim();
        SanitizedError = null;
        SentAtUtc = utcNow;
    }

    public void MarkFailed(string? sanitizedError, int attemptCount)
    {
        Status = "Failed";
        AttemptCount = Math.Max(1, attemptCount);
        SanitizedError = string.IsNullOrWhiteSpace(sanitizedError) ? "Delivery failed." : sanitizedError.Trim();
    }
}

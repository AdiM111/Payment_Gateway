using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Notifications;

/// <summary>
/// Coordinates template rendering, provider selection, bounded transient retry, persistent EmailDeliveryRecords,
/// and sanitized audit entries without ever logging reset tokens or email credentials.
/// </summary>
public sealed class TransactionalEmailDeliveryService : IPasswordResetDispatcher, ISecurityNotificationService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IEnumerable<IEmailSender> _senders;
    private readonly ITransactionalEmailTemplateService _templates;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IOptionsMonitor<EmailOptions> _options;
    private readonly ILogger<TransactionalEmailDeliveryService> _logger;

    public TransactionalEmailDeliveryService(
        PaymentGatewayDbContext dbContext,
        IEnumerable<IEmailSender> senders,
        ITransactionalEmailTemplateService templates,
        IClock clock,
        ICorrelationContext correlationContext,
        IOptionsMonitor<EmailOptions> options,
        ILogger<TransactionalEmailDeliveryService> logger)
    {
        _dbContext = dbContext;
        _senders = senders;
        _templates = templates;
        _clock = clock;
        _correlationContext = correlationContext;
        _options = options;
        _logger = logger;
    }

    public Task DispatchResetTokenAsync(
        string email,
        string fullName,
        string resetToken,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var message = _templates.BuildPasswordResetEmail(email, fullName, resetToken, expiresAtUtc);
        return DispatchTrackedAsync(message, cancellationToken);
    }

    public Task SendSecurityNotificationAsync(
        string email,
        string fullName,
        string eventTitle,
        string summary,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken = default)
    {
        var message = _templates.BuildSecurityNotificationEmail(email, fullName, eventTitle, summary, occurredAtUtc);
        return DispatchBestEffortAsync(message, cancellationToken);
    }

    public Task SendMfaEnrollmentNotificationAsync(
        string email,
        string fullName,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken = default)
    {
        var message = _templates.BuildMfaEnrollmentNotificationEmail(email, fullName, occurredAtUtc);
        return DispatchBestEffortAsync(message, cancellationToken);
    }

    public Task SendMfaSecurityChangeAsync(
        string email,
        string fullName,
        string changeDescription,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken = default)
    {
        var message = _templates.BuildMfaSecurityChangeEmail(email, fullName, changeDescription, occurredAtUtc);
        return DispatchBestEffortAsync(message, cancellationToken);
    }

    private async Task DispatchBestEffortAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await DispatchTrackedAsync(message, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Secondary security email notification {TemplateName} failed cleanly without blocking auth flow.",
                message.TemplateName);
        }
    }

    private async Task DispatchTrackedAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var opts = _options.CurrentValue;
        var configuredProvider = string.IsNullOrWhiteSpace(opts.Provider) ? "DevelopmentLog" : opts.Provider.Trim();
        var sender = _senders.FirstOrDefault(s =>
            string.Equals(s.ProviderName, configuredProvider, StringComparison.OrdinalIgnoreCase))
            ?? _senders.FirstOrDefault(s =>
                string.Equals(s.ProviderName, "DevelopmentLog", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Email provider '{configuredProvider}' is not registered.");

        var now = _clock.UtcNow;
        var record = EmailDeliveryRecord.Create(
            message.ToEmail,
            message.TemplateName,
            message.Subject,
            sender.ProviderName,
            now);

        var maxAttempts = 1 + Math.Clamp(opts.MaxRetries, 0, 3);
        EmailSendResult lastResult = new(false, sender.ProviderName, null, false, "Not attempted.");
        var attempts = 0;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            attempts = attempt;
            lastResult = await sender.SendAsync(message, cancellationToken);
            if (lastResult.Succeeded || !lastResult.IsTransientFailure || attempt >= maxAttempts)
            {
                break;
            }

            var delayMs = (int)Math.Min(1500, 150 * Math.Pow(2, attempt - 1)) + RandomNumberGenerator.GetInt32(0, 60);
            await Task.Delay(delayMs, cancellationToken);
        }

        var completedAt = _clock.UtcNow;
        if (lastResult.Succeeded)
        {
            record.MarkSent(lastResult.ProviderMessageId, attempts, completedAt);
        }
        else
        {
            record.MarkFailed(DiagnosticSanitizer.SanitizeText(lastResult.ErrorSummary, 300), attempts);
            _logger.LogWarning(
                "Transactional email failed: Template={TemplateName}, Provider={Provider}, Attempts={Attempts}, Error={Error}",
                message.TemplateName,
                sender.ProviderName,
                attempts,
                record.SanitizedError);
        }

        _dbContext.EmailDeliveryRecords.Add(record);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: "system:email",
            action: lastResult.Succeeded ? "email.dispatched" : "email.delivery_failed",
            resourceType: "EmailDelivery",
            resourceId: record.Id.ToString("D"),
            outcome: lastResult.Succeeded ? "success" : "failure",
            utcNow: completedAt,
            correlationId: _correlationContext.CorrelationId,
            details: $"Template={message.TemplateName};Provider={sender.ProviderName};Attempts={attempts}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

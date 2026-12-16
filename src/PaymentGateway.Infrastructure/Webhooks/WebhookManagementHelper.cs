using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

internal static partial class WebhookManagementHelper
{
    [GeneratedRegex(@"(Bearer|ApiKey|whsec_[A-Za-z0-9_-]+|pg_(test|live)_[A-Za-z0-9_.-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveTokenPattern();

    public static bool CanRetry(WebhookDelivery delivery, MerchantWebhookEndpoint? endpoint) =>
        endpoint is { Status: WebhookEndpointStatus.Active } &&
        delivery.Status is WebhookDeliveryStatus.Failed or WebhookDeliveryStatus.DeadLettered or WebhookDeliveryStatus.Retrying;

    public static string? SanitizeError(string? rawError)
    {
        if (string.IsNullOrWhiteSpace(rawError))
        {
            return null;
        }

        var cleaned = SensitiveTokenPattern().Replace(rawError, "[REDACTED]");
        return cleaned.Length > 300 ? $"{cleaned[..300]}..." : cleaned;
    }

    public static async Task<RetryWebhookDeliveryResultDto> ExecuteManualRetryAsync(
        PaymentGatewayDbContext dbContext,
        IWebhookDeliveryProcessor deliveryProcessor,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        Guid deliveryId,
        Guid? requiredMerchantId,
        string actor,
        CancellationToken cancellationToken)
    {
        var delivery = await dbContext.WebhookDeliveries
            .FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken)
            ?? throw new NotFoundException("webhook_delivery_not_found", $"Webhook delivery '{deliveryId}' was not found.");

        var endpoint = await dbContext.MerchantWebhookEndpoints
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == delivery.MerchantWebhookEndpointId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", "Owning webhook endpoint was not found.");

        if (requiredMerchantId.HasValue && endpoint.MerchantId != requiredMerchantId.Value)
        {
            throw new NotFoundException("webhook_delivery_not_found", $"Webhook delivery '{deliveryId}' was not found.");
        }

        if (endpoint.Status != WebhookEndpointStatus.Active)
        {
            throw new DomainException(
                "webhook_endpoint_not_active",
                $"Cannot retry delivery while endpoint '{endpoint.PublicId}' is in '{endpoint.Status}' status.");
        }

        if (delivery.Status is WebhookDeliveryStatus.Pending or WebhookDeliveryStatus.Processing)
        {
            throw new ConflictException(
                "delivery_already_queued",
                "This webhook delivery is already queued or currently processing.");
        }

        var now = clock.UtcNow;
        delivery.QueueManualRetry(now);

        auditRecorder.Record(AuditEntry.Record(
            actor: actor,
            action: "webhook_delivery.retry_requested",
            resourceType: "WebhookDelivery",
            resourceId: delivery.Id.ToString("D"),
            outcome: "queued",
            utcNow: now,
            merchantId: endpoint.MerchantId,
            correlationId: correlationContext.CorrelationId,
            details: $"Endpoint={endpoint.PublicId};EventType={delivery.EventType}"));

        await dbContext.SaveChangesAsync(cancellationToken);

        var claimedAndExecuted = await deliveryProcessor.ProcessSingleAsync(delivery.Id, cancellationToken);
        if (!claimedAndExecuted)
        {
            throw new ConflictException(
                "delivery_already_processing",
                "This webhook delivery was already claimed by another worker or retry request.");
        }

        var updated = await dbContext.WebhookDeliveries
            .AsNoTracking()
            .FirstAsync(d => d.Id == delivery.Id, cancellationToken);

        return new RetryWebhookDeliveryResultDto(
            updated.Id,
            $"evt_{updated.OutboxMessageId:N}",
            updated.Status.ToString(),
            updated.AttemptCount,
            updated.MaxAttempts,
            updated.LastResponseStatusCode,
            updated.ResponseClass,
            SanitizeError(updated.LastError),
            updated.LastAttemptAtUtc,
            updated.NextAttemptAtUtc,
            updated.DeliveredAtUtc);
    }

    public static string EncodeOffsetCursor(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"off|{offset}"));

    public static int DecodeOffsetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return 0;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('|');
            if (parts.Length == 2 &&
                parts[0] == "off" &&
                int.TryParse(parts[1], out var offset) &&
                offset >= 0)
            {
                return offset;
            }
        }
        catch
        {
            // Ignore malformed cursor
        }

        return 0;
    }
}

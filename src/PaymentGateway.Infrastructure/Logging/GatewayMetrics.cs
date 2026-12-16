using System.Diagnostics.Metrics;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// OpenTelemetry-compatible metrics for webhook ingestion, delivery retries, outbox backlog, and reconciliation.
/// Uses strictly low-cardinality tags and never includes sensitive IDs or secrets.
/// </summary>
public sealed class GatewayMetrics : IGatewayMetrics, IDisposable
{
    public const string MeterName = "PaymentGateway";

    private readonly Meter _meter;
    private readonly Counter<long> _webhookReceived;
    private readonly Counter<long> _invalidSignature;
    private readonly Counter<long> _duplicateWebhook;
    private readonly Counter<long> _eventProcessingFailures;
    private readonly Counter<long> _webhookDelivered;
    private readonly Counter<long> _webhookDeliveryFailed;
    private readonly Counter<long> _webhookRetries;
    private readonly Counter<long> _reconciliationFailures;

    private long _outboxBacklog;
    private double _oldestPendingAgeSeconds;

    public GatewayMetrics()
    {
        _meter = new Meter(MeterName, "1.0.0");

        _webhookReceived = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.inbound.received",
            description: "Total inbound provider webhook requests received.");

        _invalidSignature = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.inbound.invalid_signature",
            description: "Total inbound provider webhooks rejected due to invalid signatures or timestamps.");

        _duplicateWebhook = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.inbound.duplicate",
            description: "Total duplicate inbound provider webhook events safely ignored.");

        _eventProcessingFailures = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.inbound.failures",
            description: "Total inbound provider webhook events that failed processing.");

        _webhookDelivered = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.outbound.delivered",
            description: "Total outbound merchant webhook deliveries succeeded.");

        _webhookDeliveryFailed = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.outbound.failed",
            description: "Total outbound merchant webhook deliveries failed or exhausted.");

        _webhookRetries = _meter.CreateCounter<long>(
            "payment_gateway.webhooks.outbound.retries",
            description: "Total outbound merchant webhook delivery retry attempts scheduled.");

        _reconciliationFailures = _meter.CreateCounter<long>(
            "payment_gateway.reconciliation.failures",
            description: "Total background reconciliation failures.");

        _meter.CreateObservableGauge(
            "payment_gateway.outbox.backlog",
            () => Volatile.Read(ref _outboxBacklog),
            description: "Current number of pending/failed outbox messages awaiting dispatch.");

        _meter.CreateObservableGauge(
            "payment_gateway.outbox.oldest_pending_age_seconds",
            () => Volatile.Read(ref _oldestPendingAgeSeconds),
            unit: "s",
            description: "Age in seconds of the oldest pending outbox message.");
    }

    public void RecordWebhookReceived(string provider) =>
        _webhookReceived.Add(1, new KeyValuePair<string, object?>("provider", provider));

    public void RecordInvalidWebhookSignature(string provider) =>
        _invalidSignature.Add(1, new KeyValuePair<string, object?>("provider", provider));

    public void RecordDuplicateWebhook(string provider) =>
        _duplicateWebhook.Add(1, new KeyValuePair<string, object?>("provider", provider));

    public void RecordEventProcessingFailure(string provider, string reason) =>
        _eventProcessingFailures.Add(
            1,
            new KeyValuePair<string, object?>("provider", provider),
            new KeyValuePair<string, object?>("reason", reason));

    public void RecordWebhookDeliveryOutcome(bool succeeded, string responseClass)
    {
        var tag = new KeyValuePair<string, object?>("response_class", responseClass);
        if (succeeded)
        {
            _webhookDelivered.Add(1, tag);
        }
        else
        {
            _webhookDeliveryFailed.Add(1, tag);
        }
    }

    public void RecordWebhookDeliveryRetry(string responseClass) =>
        _webhookRetries.Add(1, new KeyValuePair<string, object?>("response_class", responseClass));

    public void RecordReconciliationFailure(string entityType) =>
        _reconciliationFailures.Add(1, new KeyValuePair<string, object?>("entity_type", entityType));

    public void UpdateOutboxBacklog(long pendingCount, double oldestPendingAgeSeconds)
    {
        Volatile.Write(ref _outboxBacklog, Math.Max(0, pendingCount));
        Volatile.Write(ref _oldestPendingAgeSeconds, Math.Max(0, oldestPendingAgeSeconds));
    }

    public void Dispose() => _meter.Dispose();
}

using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Transactional outbox record ensuring reliable post-commit event publication.
/// </summary>
public sealed class OutboxMessage : BaseEntity<Guid>
{
    public string AggregateType { get; private set; } = string.Empty;

    public Guid AggregateId { get; private set; }

    public string EventType { get; private set; } = string.Empty;

    public string Payload { get; private set; } = string.Empty;

    public string? CorrelationId { get; private set; }

    public OutboxMessageStatus Status { get; private set; }

    public int RetryCount { get; private set; }

    public string? Error { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? NextAttemptAtUtc { get; private set; }

    public DateTimeOffset? LockedUntilUtc { get; private set; }

    public DateTimeOffset? ProcessedAtUtc { get; private set; }

    private OutboxMessage()
    {
    }

    private OutboxMessage(
        Guid id,
        string aggregateType,
        Guid aggregateId,
        string eventType,
        string payload,
        string? correlationId,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        AggregateType = aggregateType;
        AggregateId = aggregateId;
        EventType = eventType;
        Payload = payload;
        CorrelationId = correlationId;
        Status = OutboxMessageStatus.Pending;
        RetryCount = 0;
        CreatedAtUtc = createdAtUtc;
        NextAttemptAtUtc = createdAtUtc;
    }

    public static OutboxMessage Create(
        string aggregateType,
        Guid aggregateId,
        string eventType,
        string payload,
        DateTimeOffset utcNow,
        string? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(aggregateType))
        {
            throw new DomainException("invalid_aggregate_type", "AggregateType is required.");
        }

        if (aggregateId == Guid.Empty)
        {
            throw new DomainException("invalid_aggregate_id", "AggregateId is required.");
        }

        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new DomainException("invalid_event_type", "EventType is required.");
        }

        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new DomainException("invalid_payload", "Outbox payload is required.");
        }

        return new OutboxMessage(
            Guid.NewGuid(),
            aggregateType.Trim(),
            aggregateId,
            eventType.Trim(),
            payload,
            string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim(),
            utcNow);
    }

    public void MarkProcessed(DateTimeOffset utcNow)
    {
        Status = OutboxMessageStatus.Processed;
        ProcessedAtUtc = utcNow;
        LockedUntilUtc = null;
        Error = null;
    }

    public void MarkFailed(string error, DateTimeOffset utcNow, DateTimeOffset? nextAttemptAtUtc = null)
    {
        RetryCount++;
        Status = OutboxMessageStatus.Failed;
        Error = string.IsNullOrWhiteSpace(error) ? "Outbox processing failed." : error.Trim();
        ProcessedAtUtc = utcNow;
        NextAttemptAtUtc = nextAttemptAtUtc ?? utcNow.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(RetryCount, 8))));
        LockedUntilUtc = null;
    }
}

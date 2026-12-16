using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Immutable security and operational audit trail entry.
/// </summary>
public sealed class AuditEntry : BaseEntity<Guid>
{
    public Guid? MerchantId { get; private set; }

    public string Actor { get; private set; } = string.Empty;

    public string Action { get; private set; } = string.Empty;

    public string ResourceType { get; private set; } = string.Empty;

    public string ResourceId { get; private set; } = string.Empty;

    public string Outcome { get; private set; } = string.Empty;

    public string? CorrelationId { get; private set; }

    public string? Details { get; private set; }

    public DateTimeOffset TimestampUtc { get; private set; }

    private AuditEntry()
    {
    }

    private AuditEntry(
        Guid id,
        Guid? merchantId,
        string actor,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        string? correlationId,
        string? details,
        DateTimeOffset timestampUtc)
    {
        Id = id;
        MerchantId = merchantId;
        Actor = actor;
        Action = action;
        ResourceType = resourceType;
        ResourceId = resourceId;
        Outcome = outcome;
        CorrelationId = correlationId;
        Details = details;
        TimestampUtc = timestampUtc;
    }

    public static AuditEntry Record(
        string actor,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        DateTimeOffset utcNow,
        Guid? merchantId = null,
        string? correlationId = null,
        string? details = null)
    {
        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new DomainException("invalid_audit_actor", "Audit actor is required.");
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            throw new DomainException("invalid_audit_action", "Audit action is required.");
        }

        if (string.IsNullOrWhiteSpace(resourceType) || string.IsNullOrWhiteSpace(resourceId))
        {
            throw new DomainException("invalid_audit_resource", "Audit resource type and identifier are required.");
        }

        if (string.IsNullOrWhiteSpace(outcome))
        {
            throw new DomainException("invalid_audit_outcome", "Audit outcome is required.");
        }

        return new AuditEntry(
            Guid.NewGuid(),
            merchantId,
            actor.Trim(),
            action.Trim(),
            resourceType.Trim(),
            resourceId.Trim(),
            outcome.Trim(),
            string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim(),
            string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
            utcNow);
    }
}

namespace PaymentGateway.Domain.Events;

/// <summary>
/// Base record for immutable domain events stamped in UTC.
/// </summary>
public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();

    public DateTimeOffset OccurredOnUtc { get; } = DateTimeOffset.UtcNow;
}

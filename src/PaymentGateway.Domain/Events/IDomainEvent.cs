namespace PaymentGateway.Domain.Events;

/// <summary>
/// Marker contract for domain events raised within an aggregate boundary.
/// </summary>
public interface IDomainEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredOnUtc { get; }
}

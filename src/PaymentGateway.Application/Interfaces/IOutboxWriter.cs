using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Enqueues transactional outbox messages to be committed alongside aggregate state changes.
/// </summary>
public interface IOutboxWriter
{
    void Enqueue(OutboxMessage message);
}

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Base aggregate root supporting optimistic concurrency and UTC audit timestamps.
/// </summary>
public abstract class AggregateRoot<TId> : BaseEntity<TId>
    where TId : notnull
{
    public DateTimeOffset CreatedAtUtc { get; protected init; }

    public DateTimeOffset? UpdatedAtUtc { get; protected set; }

    public byte[] RowVersion { get; protected set; } = [];
}

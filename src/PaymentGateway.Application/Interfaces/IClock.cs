namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Abstraction over system time to enable deterministic testing in UTC.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Provides the correlation identifier for the current execution scope.
/// </summary>
public interface ICorrelationContext
{
    string CorrelationId { get; }
}

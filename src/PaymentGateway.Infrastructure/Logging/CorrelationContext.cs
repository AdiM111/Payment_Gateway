using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Scoped holder for the active request or background job correlation identifier.
/// </summary>
public sealed class CorrelationContext : ICorrelationContext
{
    private string _correlationId = Guid.NewGuid().ToString("N");

    public string CorrelationId => _correlationId;

    public void SetCorrelationId(string correlationId)
    {
        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            _correlationId = correlationId;
        }
    }
}

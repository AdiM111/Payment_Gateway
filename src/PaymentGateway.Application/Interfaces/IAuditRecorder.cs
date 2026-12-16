using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Persists security and administrative audit entries within the active persistence boundary.
/// </summary>
public interface IAuditRecorder
{
    void Record(AuditEntry entry);
}

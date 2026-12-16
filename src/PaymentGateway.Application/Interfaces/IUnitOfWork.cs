namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Persistence commit boundary for application use cases.
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Read-only cross-merchant query service for Admin API credential inspection.
/// Never returns raw secrets or credential hashes.
/// </summary>
public interface IAdminApiCredentialQueryService
{
    Task<PagedResult<AdminApiCredentialSummaryDto>> ListCredentialsAsync(
        AdminListApiCredentialsQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminApiCredentialDetailsDto> GetCredentialDetailsAsync(
        string credentialPublicId,
        CancellationToken cancellationToken = default);
}

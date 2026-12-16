using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Read-only administrative query service for cross-merchant refund inspection and summaries.
/// </summary>
public interface IAdminRefundQueryService
{
    Task<AdminRefundPageResult> ListRefundsAsync(
        AdminListRefundsQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminRefundDetailsDto> GetRefundDetailsAsync(
        string refundPublicId,
        CancellationToken cancellationToken = default);
}

using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Read-only administrative query service for cross-merchant payment and transaction attempt inspection.
/// </summary>
public interface IAdminPaymentQueryService
{
    Task<PagedResult<AdminPaymentSummaryDto>> ListPaymentsAsync(
        AdminListPaymentsQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminPaymentDetailsDto> GetPaymentDetailsAsync(
        string paymentPublicId,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdminTransactionDto>> ListTransactionsAsync(
        AdminListTransactionsQuery query,
        CancellationToken cancellationToken = default);
}

using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

public interface IRefundService
{
    Task<RefundOperationResult> CreateRefundAsync(
        string paymentPublicId,
        CreateRefundRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<RefundOperationResult> CreateAdminRefundAsync(
        string paymentPublicId,
        CreateRefundRequest request,
        string idempotencyKey,
        string adminActor,
        CancellationToken cancellationToken = default);

    Task<RefundDto> GetRefundAsync(
        string refundPublicId,
        CancellationToken cancellationToken = default);

    Task<PagedResult<RefundDto>> ListByPaymentAsync(
        string paymentPublicId,
        ListRefundsQuery query,
        CancellationToken cancellationToken = default);
}

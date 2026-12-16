using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

public interface IPaymentService
{
    Task<PaymentOperationResult> CreatePaymentAsync(
        CreatePaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<PaymentOperationResult> AuthorizePaymentAsync(
        string paymentPublicId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<PaymentOperationResult> VerifyPaymentAsync(
        string paymentPublicId,
        VerifyPaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<PaymentOperationResult> CapturePaymentAsync(
        string paymentPublicId,
        CapturePaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<PaymentOperationResult> CancelPaymentAsync(
        string paymentPublicId,
        CancelPaymentRequest? request,
        string? idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<PaymentDto> GetPaymentAsync(
        string paymentPublicId,
        CancellationToken cancellationToken = default);

    Task<PagedResult<PaymentDto>> ListPaymentsAsync(
        ListPaymentsQuery query,
        CancellationToken cancellationToken = default);
}

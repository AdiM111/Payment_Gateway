using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Cross-merchant administrative webhook endpoint & delivery monitoring and manual retry service.
/// </summary>
public interface IAdminWebhookService
{
    Task<PagedResult<AdminWebhookEndpointSummaryDto>> ListEndpointsAsync(
        AdminListWebhookEndpointsQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminWebhookEndpointDetailsDto> GetEndpointDetailsAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default);

    Task<MerchantWebhookEndpointDto> ActivateEndpointAsync(
        string endpointPublicId,
        string adminActor,
        CancellationToken cancellationToken = default);

    Task<MerchantWebhookEndpointDto> DeactivateEndpointAsync(
        string endpointPublicId,
        string adminActor,
        CancellationToken cancellationToken = default);

    Task<MerchantWebhookEndpointDto> UpdateEndpointAsync(
        string endpointPublicId,
        UpdateWebhookEndpointRequest request,
        string adminActor,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdminWebhookDeliverySummaryDto>> ListDeliveriesAsync(
        AdminListWebhookDeliveriesQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminWebhookDeliveryDetailsDto> GetDeliveryDetailsAsync(
        Guid deliveryId,
        CancellationToken cancellationToken = default);

    Task<RetryWebhookDeliveryResultDto> RetryDeliveryAsync(
        Guid deliveryId,
        string adminActor,
        CancellationToken cancellationToken = default);
}

import { apiClient } from './apiClient';
import { API_ENDPOINTS } from './api/apiConfig';
import type {
  AdminListWebhookDeliveriesQuery,
  AdminListWebhookEndpointsQuery,
  AdminWebhookDeliveryDetailsDto,
  AdminWebhookDeliverySummaryDto,
  AdminWebhookEndpointDetailsDto,
  AdminWebhookEndpointSummaryDto,
  CreatedMerchantWebhookEndpointDto,
  CreateWebhookEndpointRequest,
  MerchantWebhookEndpointDto,
  PagedResult,
  RetryWebhookDeliveryResultDto,
  RotatedWebhookSecretDto,
  UpdateWebhookEndpointRequest,
  WebhookDeliveryDto,
} from '../types/gateway';

export const webhookService = {
  // Admin cross-merchant APIs
  async listAdminEndpoints(
    query: AdminListWebhookEndpointsQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminWebhookEndpointSummaryDto>> {
    const { data } = await apiClient.get<PagedResult<AdminWebhookEndpointSummaryDto>>(
      API_ENDPOINTS.adminWebhookEndpoints,
      {
        params: {
          pageSize: query.pageSize ?? 25,
          cursor: query.cursor || undefined,
          search: query.search || undefined,
          merchantId: query.merchantId || undefined,
          status: query.status || undefined,
          sortDirection: query.sortDirection || undefined,
        },
        signal,
      },
    );
    return data;
  },

  async getAdminEndpointDetails(
    endpointId: string,
    signal?: AbortSignal,
  ): Promise<AdminWebhookEndpointDetailsDto> {
    const { data } = await apiClient.get<AdminWebhookEndpointDetailsDto>(
      `${API_ENDPOINTS.adminWebhookEndpoints}/${endpointId}`,
      { signal },
    );
    return data;
  },

  async updateAdminEndpoint(
    endpointId: string,
    request: UpdateWebhookEndpointRequest,
  ): Promise<MerchantWebhookEndpointDto> {
    const { data } = await apiClient.put<MerchantWebhookEndpointDto>(
      `${API_ENDPOINTS.adminWebhookEndpoints}/${endpointId}`,
      request,
    );
    return data;
  },

  async activateAdminEndpoint(endpointId: string): Promise<MerchantWebhookEndpointDto> {
    const { data } = await apiClient.post<MerchantWebhookEndpointDto>(
      `${API_ENDPOINTS.adminWebhookEndpoints}/${endpointId}/activate`,
    );
    return data;
  },

  async deactivateAdminEndpoint(endpointId: string): Promise<MerchantWebhookEndpointDto> {
    const { data } = await apiClient.post<MerchantWebhookEndpointDto>(
      `${API_ENDPOINTS.adminWebhookEndpoints}/${endpointId}/deactivate`,
    );
    return data;
  },

  async listAdminDeliveries(
    query: AdminListWebhookDeliveriesQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminWebhookDeliverySummaryDto>> {
    const { data } = await apiClient.get<PagedResult<AdminWebhookDeliverySummaryDto>>(
      API_ENDPOINTS.adminWebhookDeliveries,
      {
        params: {
          pageSize: query.pageSize ?? 25,
          cursor: query.cursor || undefined,
          search: query.search || undefined,
          status: query.status || undefined,
          eventType: query.eventType || undefined,
          merchantId: query.merchantId || undefined,
          endpointId: query.endpointId || undefined,
          fromUtc: query.fromUtc || undefined,
          toUtc: query.toUtc || undefined,
          sortDirection: query.sortDirection || undefined,
        },
        signal,
      },
    );
    return data;
  },

  async getAdminDeliveryDetails(
    deliveryId: string,
    signal?: AbortSignal,
  ): Promise<AdminWebhookDeliveryDetailsDto> {
    const { data } = await apiClient.get<AdminWebhookDeliveryDetailsDto>(
      `${API_ENDPOINTS.adminWebhookDeliveries}/${deliveryId}`,
      { signal },
    );
    return data;
  },

  async retryAdminDelivery(deliveryId: string): Promise<RetryWebhookDeliveryResultDto> {
    const { data } = await apiClient.post<RetryWebhookDeliveryResultDto>(
      `${API_ENDPOINTS.adminWebhookDeliveries}/${deliveryId}/retry`,
    );
    return data;
  },

  // Merchant-scoped APIs
  async listEndpoints(signal?: AbortSignal): Promise<MerchantWebhookEndpointDto[]> {
    const { data } = await apiClient.get<MerchantWebhookEndpointDto[]>(
      API_ENDPOINTS.webhooksEndpoints,
      { signal },
    );
    return data;
  },

  async createEndpoint(
    request: CreateWebhookEndpointRequest,
  ): Promise<CreatedMerchantWebhookEndpointDto> {
    const { data } = await apiClient.post<CreatedMerchantWebhookEndpointDto>(
      API_ENDPOINTS.webhooksEndpoints,
      request,
    );
    return data;
  },

  async updateEndpoint(
    endpointId: string,
    request: UpdateWebhookEndpointRequest,
  ): Promise<MerchantWebhookEndpointDto> {
    const { data } = await apiClient.put<MerchantWebhookEndpointDto>(
      `${API_ENDPOINTS.webhooksEndpoints}/${endpointId}`,
      request,
    );
    return data;
  },

  async activateEndpoint(endpointId: string): Promise<MerchantWebhookEndpointDto> {
    const { data } = await apiClient.post<MerchantWebhookEndpointDto>(
      `${API_ENDPOINTS.webhooksEndpoints}/${endpointId}/activate`,
    );
    return data;
  },

  async deactivateEndpoint(endpointId: string): Promise<MerchantWebhookEndpointDto> {
    const { data } = await apiClient.post<MerchantWebhookEndpointDto>(
      `${API_ENDPOINTS.webhooksEndpoints}/${endpointId}/deactivate`,
    );
    return data;
  },

  async rotateSecret(endpointId: string): Promise<RotatedWebhookSecretDto> {
    const { data } = await apiClient.post<RotatedWebhookSecretDto>(
      `${API_ENDPOINTS.webhooksEndpoints}/${endpointId}/rotate-secret`,
    );
    return data;
  },

  async listDeliveries(
    pageSize = 25,
    cursor?: string | null,
    signal?: AbortSignal,
  ): Promise<PagedResult<WebhookDeliveryDto>> {
    const { data } = await apiClient.get<PagedResult<WebhookDeliveryDto>>(
      API_ENDPOINTS.webhooksDeliveries,
      {
        params: { pageSize, cursor: cursor || undefined },
        signal,
      },
    );
    return data;
  },

  async retryDelivery(deliveryId: string): Promise<RetryWebhookDeliveryResultDto> {
    const { data } = await apiClient.post<RetryWebhookDeliveryResultDto>(
      `${API_ENDPOINTS.webhooksDeliveries}/${deliveryId}/retry`,
    );
    return data;
  },
};

import { apiClient, createIdempotencyKey } from './apiClient';
import { API_ENDPOINTS } from './api/apiConfig';
import type {
  AdminListRefundsQuery,
  AdminRefundDetailsDto,
  AdminRefundPageResult,
  CreateRefundRequest,
  PagedResult,
  RefundDto,
} from '../types/gateway';

export const refundService = {
  async listAdminRefunds(
    query: AdminListRefundsQuery,
    signal?: AbortSignal,
  ): Promise<AdminRefundPageResult> {
    const { data } = await apiClient.get<AdminRefundPageResult>(API_ENDPOINTS.adminRefunds, {
      params: {
        pageSize: query.pageSize ?? 25,
        cursor: query.cursor || undefined,
        search: query.search || undefined,
        status: query.status || undefined,
        merchantId: query.merchantId || undefined,
        paymentId: query.paymentId || undefined,
        fromUtc: query.fromUtc || undefined,
        toUtc: query.toUtc || undefined,
        sortBy: query.sortBy || undefined,
        sortDirection: query.sortDirection || undefined,
      },
      signal,
    });
    return data;
  },

  async getAdminRefundDetails(
    refundId: string,
    signal?: AbortSignal,
  ): Promise<AdminRefundDetailsDto> {
    const { data } = await apiClient.get<AdminRefundDetailsDto>(
      `${API_ENDPOINTS.adminRefunds}/${refundId}`,
      { signal },
    );
    return data;
  },

  async createAdminRefund(
    paymentId: string,
    request: CreateRefundRequest,
    idempotencyKey?: string,
  ): Promise<RefundDto> {
    const { data } = await apiClient.post<RefundDto>(
      `${API_ENDPOINTS.adminPayments}/${paymentId}/refunds`,
      request,
      {
        headers: {
          'Idempotency-Key': idempotencyKey || createIdempotencyKey('adm_ref_ui'),
        },
      },
    );
    return data;
  },

  async listPaymentRefunds(
    paymentId: string,
    pageSize = 25,
    cursor?: string | null,
    signal?: AbortSignal,
  ): Promise<PagedResult<RefundDto>> {
    const { data } = await apiClient.get<PagedResult<RefundDto>>(
      `/api/v1/payments/${paymentId}/refunds`,
      {
        params: { pageSize, cursor: cursor || undefined },
        signal,
      },
    );
    return data;
  },

  async getRefund(refundId: string, signal?: AbortSignal): Promise<RefundDto> {
    const { data } = await apiClient.get<RefundDto>(`/api/v1/refunds/${refundId}`, { signal });
    return data;
  },

  async createRefund(
    paymentId: string,
    request: CreateRefundRequest,
    idempotencyKey?: string,
  ): Promise<RefundDto> {
    const { data } = await apiClient.post<RefundDto>(
      `/api/v1/payments/${paymentId}/refunds`,
      request,
      {
        headers: {
          'Idempotency-Key': idempotencyKey || createIdempotencyKey('ref_ui'),
        },
      },
    );
    return data;
  },
};

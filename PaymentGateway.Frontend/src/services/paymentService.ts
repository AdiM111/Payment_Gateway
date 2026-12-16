import { apiClient, createIdempotencyKey } from './apiClient';
import { API_ENDPOINTS } from './api/apiConfig';
import type {
  AdminListPaymentsQuery,
  AdminPaymentDetailsDto,
  AdminPaymentSummaryDto,
  CancelPaymentRequest,
  CapturePaymentRequest,
  CreatePaymentRequest,
  ListPaymentsQuery,
  PagedResult,
  PaymentDto,
  VerifyPaymentRequest,
} from '../types/gateway';

export const paymentService = {
  async listAdminPayments(
    query: AdminListPaymentsQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminPaymentSummaryDto>> {
    const { data } = await apiClient.get<PagedResult<AdminPaymentSummaryDto>>(
      API_ENDPOINTS.adminPayments,
      {
        params: {
          pageSize: query.pageSize ?? 25,
          cursor: query.cursor || undefined,
          search: query.search || undefined,
          status: query.status || undefined,
          merchantId: query.merchantId || undefined,
          currency: query.currency || undefined,
          minAmount: query.minAmount ?? undefined,
          maxAmount: query.maxAmount ?? undefined,
          fromUtc: query.fromUtc || undefined,
          toUtc: query.toUtc || undefined,
          sortBy: query.sortBy || undefined,
          sortDirection: query.sortDirection || undefined,
        },
        signal,
      },
    );
    return data;
  },

  async getAdminPaymentDetails(
    paymentId: string,
    signal?: AbortSignal,
  ): Promise<AdminPaymentDetailsDto> {
    const { data } = await apiClient.get<AdminPaymentDetailsDto>(
      `${API_ENDPOINTS.adminPayments}/${paymentId}`,
      { signal },
    );
    return data;
  },

  async listPayments(
    query: ListPaymentsQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<PaymentDto>> {
    const { data } = await apiClient.get<PagedResult<PaymentDto>>(API_ENDPOINTS.payments, {
      params: {
        pageSize: query.pageSize ?? 25,
        cursor: query.cursor || undefined,
        status: query.status || undefined,
        fromUtc: query.fromUtc || undefined,
        toUtc: query.toUtc || undefined,
        merchantReference: query.merchantReference || undefined,
      },
      signal,
    });
    return data;
  },

  async getPayment(paymentId: string, signal?: AbortSignal): Promise<PaymentDto> {
    const { data } = await apiClient.get<PaymentDto>(`${API_ENDPOINTS.payments}/${paymentId}`, {
      signal,
    });
    return data;
  },

  async createPayment(
    request: CreatePaymentRequest,
    idempotencyKey?: string,
  ): Promise<PaymentDto> {
    const { data } = await apiClient.post<PaymentDto>(API_ENDPOINTS.payments, request, {
      headers: {
        'Idempotency-Key': idempotencyKey || createIdempotencyKey('pay_ui'),
      },
    });
    return data;
  },

  async authorizePayment(paymentId: string, idempotencyKey?: string): Promise<PaymentDto> {
    const { data } = await apiClient.post<PaymentDto>(
      `${API_ENDPOINTS.payments}/${paymentId}/authorize`,
      {},
      {
        headers: {
          'Idempotency-Key': idempotencyKey || createIdempotencyKey('auth_ui'),
        },
      },
    );
    return data;
  },

  async verifyPayment(
    paymentId: string,
    request: VerifyPaymentRequest,
    idempotencyKey?: string,
  ): Promise<PaymentDto> {
    const { data } = await apiClient.post<PaymentDto>(
      `${API_ENDPOINTS.payments}/${paymentId}/verify`,
      request,
      {
        headers: {
          'Idempotency-Key': idempotencyKey || createIdempotencyKey('ver_ui'),
        },
      },
    );
    return data;
  },

  async capturePayment(
    paymentId: string,
    request?: CapturePaymentRequest,
    idempotencyKey?: string,
  ): Promise<PaymentDto> {
    const { data } = await apiClient.post<PaymentDto>(
      `${API_ENDPOINTS.payments}/${paymentId}/capture`,
      request ?? {},
      {
        headers: {
          'Idempotency-Key': idempotencyKey || createIdempotencyKey('cap_ui'),
        },
      },
    );
    return data;
  },

  async cancelPayment(
    paymentId: string,
    request?: CancelPaymentRequest,
    idempotencyKey?: string,
  ): Promise<PaymentDto> {
    const { data } = await apiClient.post<PaymentDto>(
      `${API_ENDPOINTS.payments}/${paymentId}/cancel`,
      request ?? {},
      {
        headers: {
          'Idempotency-Key': idempotencyKey || createIdempotencyKey('can_ui'),
        },
      },
    );
    return data;
  },
};

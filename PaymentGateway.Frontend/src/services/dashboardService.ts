import type { AxiosError } from 'axios';
import { apiClient } from './apiClient';
import { API_ENDPOINTS } from './api/apiConfig';
import {
  ApiError,
  isRequestCanceled,
  normalizeApiError,
} from './api/apiErrorHandler';
import { merchantService } from './merchantService';
import { paymentService } from './paymentService';
import { refundService } from './refundService';
import { webhookService } from './webhookService';
import type {
  AdminDashboardAnalyticsDto,
  AdminDashboardSummaryDto,
  AdminPaymentSummaryDto,
  AdminRefundSummaryDto,
  AdminWebhookDeliverySummaryDto,
  ApiProblemDetails,
  MerchantDto,
  PaymentDto,
  WebhookDeliveryDto,
} from '../types/gateway';

export interface DashboardRecentTransaction {
  publicId: string;
  merchantPublicId?: string;
  merchantName: string | null;
  amount: number;
  currency: string;
  status: string;
  createdAtUtc: string;
}

export interface DashboardSnapshot {
  mode: 'admin' | 'merchant';
  adminSummary: AdminDashboardSummaryDto | null;
  adminAnalytics: AdminDashboardAnalyticsDto | null;
  merchants: MerchantDto[] | null;
  merchantsHasMore: boolean;
  payments: PaymentDto[];
  paymentsHasMore: boolean;
  recentTransactions: DashboardRecentTransaction[];
  adminRefunds: AdminRefundSummaryDto[];
  adminDeliveries: AdminWebhookDeliverySummaryDto[];
  deliveries: WebhookDeliveryDto[];
  errors: string[];
  summaryError: string | null;
  analyticsError: string | null;
  permissionDenied: boolean;
}

function toApiError(reason: unknown): ApiError {
  if (reason instanceof ApiError) {
    return reason;
  }
  return normalizeApiError(reason as AxiosError<ApiProblemDetails>);
}

export const dashboardService = {
  async getAdminSummary(
    query: { fromUtc: string; toUtc: string },
    signal?: AbortSignal,
  ): Promise<AdminDashboardSummaryDto> {
    const { data } = await apiClient.get<AdminDashboardSummaryDto>(
      API_ENDPOINTS.adminDashboardSummary,
      {
        params: {
          fromUtc: query.fromUtc,
          toUtc: query.toUtc,
        },
        signal,
      },
    );
    return data;
  },

  async getAdminAnalytics(
    query: { fromUtc: string; toUtc: string; currency?: string },
    signal?: AbortSignal,
  ): Promise<AdminDashboardAnalyticsDto> {
    const { data } = await apiClient.get<AdminDashboardAnalyticsDto>(
      API_ENDPOINTS.adminDashboardAnalytics,
      {
        params: {
          fromUtc: query.fromUtc,
          toUtc: query.toUtc,
          currency: query.currency || undefined,
        },
        signal,
      },
    );
    return data;
  },

  async fetchSnapshot(
    params: {
      fromUtc: string;
      toUtc: string;
      isAdmin: boolean;
      canReadPayments: boolean;
      canReadWebhooks: boolean;
    },
    signal?: AbortSignal,
  ): Promise<DashboardSnapshot> {
    const errors: string[] = [];

    if (params.isAdmin) {
      const [
        summaryResult,
        analyticsResult,
        recentPaymentsResult,
        recentRefundsResult,
        recentMerchantsResult,
        recentDeliveriesResult,
      ] = await Promise.allSettled([
        this.getAdminSummary({ fromUtc: params.fromUtc, toUtc: params.toUtc }, signal),
        this.getAdminAnalytics({ fromUtc: params.fromUtc, toUtc: params.toUtc }, signal),
        paymentService.listAdminPayments(
          { pageSize: 8, fromUtc: params.fromUtc, toUtc: params.toUtc, sortDirection: 'desc' },
          signal,
        ),
        refundService.listAdminRefunds(
          { pageSize: 8, fromUtc: params.fromUtc, toUtc: params.toUtc, sortDirection: 'desc' },
          signal,
        ),
        merchantService.listMerchants(8, null, signal),
        webhookService.listAdminDeliveries(
          {
            pageSize: 8,
            status: 'Failed',
            fromUtc: params.fromUtc,
            toUtc: params.toUtc,
            sortDirection: 'desc',
          },
          signal,
        ),
      ]);

      let permissionDenied = false;
      let summaryError: string | null = null;
      let analyticsError: string | null = null;
      let adminSummary: AdminDashboardSummaryDto | null = null;
      let adminAnalytics: AdminDashboardAnalyticsDto | null = null;

      if (summaryResult.status === 'fulfilled') {
        adminSummary = summaryResult.value;
      } else {
        if (isRequestCanceled(summaryResult.reason)) {
          throw summaryResult.reason;
        }
        const err = toApiError(summaryResult.reason);
        if (err.isForbidden) {
          permissionDenied = true;
        }
        summaryError = err.message;
        errors.push(`Dashboard summary error: ${err.message}`);
      }

      if (analyticsResult.status === 'fulfilled') {
        adminAnalytics = analyticsResult.value;
      } else {
        if (isRequestCanceled(analyticsResult.reason)) {
          throw analyticsResult.reason;
        }
        const err = toApiError(analyticsResult.reason);
        if (err.isForbidden) {
          permissionDenied = true;
        }
        analyticsError = err.message;
        errors.push(`Dashboard analytics error: ${err.message}`);
      }

      const adminPayments: AdminPaymentSummaryDto[] =
        recentPaymentsResult.status === 'fulfilled'
          ? (recentPaymentsResult.value?.items ?? []).filter(
              (p): p is AdminPaymentSummaryDto =>
                typeof p?.publicId === 'string' &&
                typeof p?.amount === 'number' &&
                typeof p?.currency === 'string',
            )
          : [];
      if (recentPaymentsResult.status === 'rejected' && !isRequestCanceled(recentPaymentsResult.reason)) {
        const err = toApiError(recentPaymentsResult.reason);
        errors.push(`Recent transactions feed error: ${err.message}`);
      }

      const adminRefunds: AdminRefundSummaryDto[] =
        recentRefundsResult.status === 'fulfilled'
          ? (recentRefundsResult.value?.items ?? []).filter(
              (r): r is AdminRefundSummaryDto =>
                typeof r?.publicId === 'string' &&
                typeof r?.amount === 'number' &&
                typeof r?.currency === 'string',
            )
          : [];
      if (recentRefundsResult.status === 'rejected' && !isRequestCanceled(recentRefundsResult.reason)) {
        const err = toApiError(recentRefundsResult.reason);
        errors.push(`Recent refunds feed error: ${err.message}`);
      }

      const merchants: MerchantDto[] | null =
        recentMerchantsResult.status === 'fulfilled'
          ? (recentMerchantsResult.value?.items ?? []).filter(
              (m): m is MerchantDto => typeof m?.publicId === 'string' && typeof m?.name === 'string',
            )
          : null;
      if (recentMerchantsResult.status === 'rejected' && !isRequestCanceled(recentMerchantsResult.reason)) {
        const err = toApiError(recentMerchantsResult.reason);
        errors.push(`Recent merchants feed error: ${err.message}`);
      }

      const adminDeliveries: AdminWebhookDeliverySummaryDto[] =
        recentDeliveriesResult.status === 'fulfilled'
          ? (recentDeliveriesResult.value?.items ?? []).filter(
              (d): d is AdminWebhookDeliverySummaryDto =>
                typeof d?.deliveryId === 'string' && typeof d?.status === 'string',
            )
          : [];
      if (recentDeliveriesResult.status === 'rejected' && !isRequestCanceled(recentDeliveriesResult.reason)) {
        const err = toApiError(recentDeliveriesResult.reason);
        errors.push(`Webhook failures feed error: ${err.message}`);
      }

      const recentTransactions: DashboardRecentTransaction[] = adminPayments.map((p) => ({
        publicId: p.publicId,
        merchantPublicId: p.merchantPublicId,
        merchantName: p.merchantName,
        amount: p.amount,
        currency: p.currency,
        status: p.status,
        createdAtUtc: p.createdAtUtc,
      }));

      return {
        mode: 'admin',
        adminSummary,
        adminAnalytics,
        merchants,
        merchantsHasMore: false,
        payments: [],
        paymentsHasMore: false,
        recentTransactions,
        adminRefunds,
        adminDeliveries,
        deliveries: [],
        errors,
        summaryError,
        analyticsError,
        permissionDenied,
      };
    }

    const paymentsPromise = params.canReadPayments
      ? paymentService.listPayments(
          {
            pageSize: 100,
            fromUtc: params.fromUtc,
            toUtc: params.toUtc,
          },
          signal,
        )
      : Promise.resolve(null);

    const deliveriesPromise = params.canReadWebhooks
      ? webhookService.listDeliveries(50, null, signal)
      : Promise.resolve(null);

    const [paymentsResult, deliveriesResult] = await Promise.allSettled([
      paymentsPromise,
      deliveriesPromise,
    ]);

    let payments: PaymentDto[] = [];
    let paymentsHasMore = false;
    let summaryError: string | null = null;
    if (paymentsResult.status === 'fulfilled' && paymentsResult.value) {
      payments = paymentsResult.value.items;
      paymentsHasMore = paymentsResult.value.hasMore;
    } else if (paymentsResult.status === 'rejected') {
      if (isRequestCanceled(paymentsResult.reason)) {
        throw paymentsResult.reason;
      }
      const err = toApiError(paymentsResult.reason);
      summaryError = err.message;
      errors.push(`Payments query failed: ${err.message}`);
    }

    let deliveries: WebhookDeliveryDto[] = [];
    if (deliveriesResult.status === 'fulfilled' && deliveriesResult.value) {
      deliveries = deliveriesResult.value.items;
    } else if (deliveriesResult.status === 'rejected' && !isRequestCanceled(deliveriesResult.reason)) {
      const err = toApiError(deliveriesResult.reason);
      errors.push(`Webhook deliveries query failed: ${err.message}`);
    }

    const recentTransactions: DashboardRecentTransaction[] = [...payments]
      .sort((a, b) => new Date(b.createdAtUtc).getTime() - new Date(a.createdAtUtc).getTime())
      .slice(0, 8)
      .map((p) => ({
        publicId: p.publicId,
        merchantName: p.merchantReference ?? 'Current Merchant',
        amount: p.amount,
        currency: p.currency,
        status: p.status,
        createdAtUtc: p.createdAtUtc,
      }));

    return {
      mode: 'merchant',
      adminSummary: null,
      adminAnalytics: null,
      merchants: null,
      merchantsHasMore: false,
      payments,
      paymentsHasMore,
      recentTransactions,
      adminRefunds: [],
      adminDeliveries: [],
      deliveries,
      errors,
      summaryError,
      analyticsError: null,
      permissionDenied: false,
    };
  },
};

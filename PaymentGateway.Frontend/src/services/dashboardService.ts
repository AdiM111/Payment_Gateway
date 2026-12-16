import { isRequestCanceled } from './api/apiErrorHandler';
import { merchantService } from './merchantService';
import { paymentService } from './paymentService';
import { webhookService } from './webhookService';
import type {
  MerchantDto,
  PaymentDto,
  WebhookDeliveryDto,
} from '../types/gateway';

export interface DashboardSnapshotRequest {
  isAdmin: boolean;
  canReadPayments: boolean;
  canReadWebhooks: boolean;
  fromUtc: string;
  toUtc: string;
  signal?: AbortSignal;
}

export interface DashboardSnapshotResult {
  merchants: MerchantDto[] | null;
  merchantsHasMore: boolean;
  payments: PaymentDto[];
  paymentsHasMore: boolean;
  deliveries: WebhookDeliveryDto[];
  errors: string[];
}

const BOUNDED_DASHBOARD_PAGE_SIZE = 100;
const BOUNDED_DELIVERY_PAGE_SIZE = 50;

export const dashboardService = {
  /**
   * Fetches bounded, deduplicated dashboard snapshots strictly from existing backend endpoints.
   * Each capability is queried in parallel and fails independently without inventing synthetic data.
   */
  async fetchSnapshot(req: DashboardSnapshotRequest): Promise<DashboardSnapshotResult> {
    const errors: string[] = [];

    const merchantsPromise = req.isAdmin
      ? merchantService.listMerchants(BOUNDED_DASHBOARD_PAGE_SIZE, null, req.signal)
      : Promise.resolve(null);

    const paymentsPromise = req.canReadPayments
      ? paymentService.listPayments(
          {
            pageSize: BOUNDED_DASHBOARD_PAGE_SIZE,
            fromUtc: req.fromUtc,
            toUtc: req.toUtc,
          },
          req.signal,
        )
      : Promise.resolve(null);

    const deliveriesPromise = req.canReadWebhooks
      ? webhookService.listDeliveries(BOUNDED_DELIVERY_PAGE_SIZE, null, req.signal)
      : Promise.resolve(null);

    const [merchantsOutcome, paymentsOutcome, deliveriesOutcome] = await Promise.allSettled([
      merchantsPromise,
      paymentsPromise,
      deliveriesPromise,
    ]);

    if (
      (merchantsOutcome.status === 'rejected' && isRequestCanceled(merchantsOutcome.reason)) ||
      (paymentsOutcome.status === 'rejected' && isRequestCanceled(paymentsOutcome.reason)) ||
      (deliveriesOutcome.status === 'rejected' && isRequestCanceled(deliveriesOutcome.reason))
    ) {
      const canceled = new Error('Dashboard request canceled.');
      canceled.name = 'CanceledError';
      throw canceled;
    }

    let merchants: MerchantDto[] | null = null;
    let merchantsHasMore = false;
    if (merchantsOutcome.status === 'fulfilled' && merchantsOutcome.value) {
      merchants = merchantsOutcome.value.items;
      merchantsHasMore = merchantsOutcome.value.hasMore;
    } else if (merchantsOutcome.status === 'rejected') {
      errors.push(
        merchantsOutcome.reason instanceof Error
          ? `Merchants API: ${merchantsOutcome.reason.message}`
          : 'Failed to load merchant totals.',
      );
    }

    let payments: PaymentDto[] = [];
    let paymentsHasMore = false;
    if (paymentsOutcome.status === 'fulfilled' && paymentsOutcome.value) {
      payments = paymentsOutcome.value.items;
      paymentsHasMore = paymentsOutcome.value.hasMore;
    } else if (paymentsOutcome.status === 'rejected') {
      errors.push(
        paymentsOutcome.reason instanceof Error
          ? `Payments API: ${paymentsOutcome.reason.message}`
          : 'Failed to load payment analytics.',
      );
    }

    let deliveries: WebhookDeliveryDto[] = [];
    if (deliveriesOutcome.status === 'fulfilled' && deliveriesOutcome.value) {
      deliveries = deliveriesOutcome.value.items;
    } else if (deliveriesOutcome.status === 'rejected') {
      errors.push(
        deliveriesOutcome.reason instanceof Error
          ? `Webhooks API: ${deliveriesOutcome.reason.message}`
          : 'Failed to load webhook delivery activity.',
      );
    }

    return {
      merchants,
      merchantsHasMore,
      payments,
      paymentsHasMore,
      deliveries,
      errors,
    };
  },
};

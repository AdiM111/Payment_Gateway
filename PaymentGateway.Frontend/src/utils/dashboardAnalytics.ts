import type {
  AdminDashboardAnalyticsDto,
  AdminDashboardSummaryDto,
  AdminPaymentSummaryDto,
  AdminRefundSummaryDto,
  AdminWebhookDeliverySummaryDto,
  MerchantDto,
  PaymentDto,
  WebhookDeliveryDto,
} from '../types/gateway';
import { formatMinorUnits, getCurrencyExponent } from './formatters';

export type DatePreset = 'today' | '7d' | '30d' | '90d' | 'custom';

export interface DateRangeSelection {
  preset: DatePreset;
  fromUtc: string;
  toUtc: string;
  customStart: string;
  customEnd: string;
}

export interface CurrencyVolumeTotal {
  currency: string;
  capturedMinorUnits: number;
  refundedMinorUnits: number;
  formattedCaptured: string;
  formattedRefunded: string;
}

export interface DashboardSummaryMetrics {
  totalMerchants: number | null;
  merchantsHasMore: boolean;
  activeMerchants: number | null;
  totalPayments: number;
  paymentsHasMore: boolean;
  successfulPayments: number;
  failedPayments: number;
  pendingPayments: number;
  cancelledPayments: number;
  refundedPaymentsCount: number;
  totalRefunds: number;
  succeededRefunds: number;
  successRatePercent: number | null;
  volumeByCurrency: CurrencyVolumeTotal[];
}

export interface DailyAnalyticsPoint {
  date: string;
  volumeMajor: number;
  refundMajor: number;
  successful: number;
  failed: number;
  pending: number;
  attemptsSucceeded: number;
  attemptsFailed: number;
  refundedPayments: number;
}

export interface StatusDistributionPoint {
  status: string;
  count: number;
  color: string;
}

export interface ActivityFeedItem {
  id: string;
  kind:
    | 'merchant_created'
    | 'payment_completed'
    | 'payment_failed'
    | 'refund_processed'
    | 'webhook_failed';
  title: string;
  detail: string;
  timestampUtc: string;
  badgeVariant: 'success' | 'warning' | 'danger' | 'neutral';
}

const SUCCESS_PAYMENT_STATUSES = new Set([
  'Authorized',
  'Captured',
  'PartiallyRefunded',
  'Refunded',
]);

const PENDING_PAYMENT_STATUSES = new Set([
  'Created',
  'RequiresAction',
  'Processing',
]);

export const PAYMENT_STATUS_COLORS: Record<string, string> = {
  Captured: '#16a34a',
  Authorized: '#22c55e',
  PartiallyRefunded: '#7c3aed',
  Refunded: '#6366f1',
  Processing: '#d97706',
  RequiresAction: '#f59e0b',
  Created: '#64748b',
  Failed: '#dc2626',
  Cancelled: '#94a3b8',
};

export function computePresetDateRange(
  preset: Exclude<DatePreset, 'custom'>,
  now: Date = new Date(),
): { fromUtc: string; toUtc: string; customStart: string; customEnd: string } {
  const to = new Date(now);
  const from = new Date(now);

  if (preset === 'today') {
    from.setUTCHours(0, 0, 0, 0);
  } else if (preset === '7d') {
    from.setUTCDate(from.getUTCDate() - 7);
    from.setUTCHours(0, 0, 0, 0);
  } else if (preset === '30d') {
    from.setUTCDate(from.getUTCDate() - 30);
    from.setUTCHours(0, 0, 0, 0);
  } else {
    from.setUTCDate(from.getUTCDate() - 90);
    from.setUTCHours(0, 0, 0, 0);
  }

  return {
    fromUtc: from.toISOString(),
    toUtc: to.toISOString(),
    customStart: from.toISOString().slice(0, 10),
    customEnd: to.toISOString().slice(0, 10),
  };
}

export function validateCustomDateRange(
  customStart: string,
  customEnd: string,
): { valid: true; fromUtc: string; toUtc: string } | { valid: false; error: string } {
  if (!customStart || !customEnd) {
    return { valid: false, error: 'Select both a start date and an end date.' };
  }

  const startMs = Date.parse(`${customStart}T00:00:00.000Z`);
  const endMs = Date.parse(`${customEnd}T23:59:59.999Z`);

  if (Number.isNaN(startMs) || Number.isNaN(endMs)) {
    return { valid: false, error: 'Invalid calendar date supplied.' };
  }

  if (startMs > endMs) {
    return { valid: false, error: 'Start date must be earlier than or equal to end date.' };
  }

  const maxSpanDays = 366;
  const spanDays = (endMs - startMs) / (1000 * 60 * 60 * 24);
  if (spanDays > maxSpanDays) {
    return {
      valid: false,
      error: `Custom date range cannot exceed ${maxSpanDays} days.`,
    };
  }

  return {
    valid: true,
    fromUtc: new Date(startMs).toISOString(),
    toUtc: new Date(endMs).toISOString(),
  };
}

export function computeDashboardSummary(
  merchants: MerchantDto[] | null,
  merchantsHasMore: boolean,
  payments: PaymentDto[],
  paymentsHasMore: boolean,
): DashboardSummaryMetrics {
  const totalMerchants = merchants ? merchants.length : null;
  const activeMerchants = merchants
    ? merchants.filter((m) => m.status.toLowerCase() === 'active').length
    : null;

  let successfulPayments = 0;
  let failedPayments = 0;
  let pendingPayments = 0;
  let cancelledPayments = 0;
  let refundedPaymentsCount = 0;

  const currencyMap = new Map<string, { captured: number; refunded: number }>();

  for (const p of payments) {
    if (SUCCESS_PAYMENT_STATUSES.has(p.status)) {
      successfulPayments += 1;
    } else if (p.status === 'Failed') {
      failedPayments += 1;
    } else if (PENDING_PAYMENT_STATUSES.has(p.status)) {
      pendingPayments += 1;
    } else if (p.status === 'Cancelled') {
      cancelledPayments += 1;
    }

    if (p.refundedAmount > 0) {
      refundedPaymentsCount += 1;
    }

    const curr = p.currency.toUpperCase();
    const existing = currencyMap.get(curr) ?? { captured: 0, refunded: 0 };
    // Distinguish actual captured volume from failed/pending intents and platform revenue.
    if (p.capturedAmount > 0) {
      existing.captured += p.capturedAmount;
    }
    if (p.refundedAmount > 0) {
      existing.refunded += p.refundedAmount;
    }
    if (existing.captured > 0 || existing.refunded > 0 || !currencyMap.has(curr)) {
      currencyMap.set(curr, existing);
    }
  }

  const totalPayments = payments.length;
  const successRatePercent =
    totalPayments > 0 ? Math.round((successfulPayments / totalPayments) * 1000) / 10 : null;

  const volumeByCurrency: CurrencyVolumeTotal[] = Array.from(currencyMap.entries())
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([currency, totals]) => ({
      currency,
      capturedMinorUnits: totals.captured,
      refundedMinorUnits: totals.refunded,
      formattedCaptured: formatMinorUnits(totals.captured, currency),
      formattedRefunded: formatMinorUnits(totals.refunded, currency),
    }));

  return {
    totalMerchants,
    merchantsHasMore,
    activeMerchants,
    totalPayments,
    paymentsHasMore,
    successfulPayments,
    failedPayments,
    pendingPayments,
    cancelledPayments,
    refundedPaymentsCount,
    totalRefunds: refundedPaymentsCount,
    succeededRefunds: refundedPaymentsCount,
    successRatePercent,
    volumeByCurrency,
  };
}

export function buildDailyAnalyticsSeries(
  payments: PaymentDto[],
  selectedCurrency: string,
): DailyAnalyticsPoint[] {
  const byDate = new Map<
    string,
    {
      volumeMinor: number;
      refundMinor: number;
      successful: number;
      failed: number;
      pending: number;
      attemptsSucceeded: number;
      attemptsFailed: number;
      refundedPayments: number;
    }
  >();

  const targetCurrency = selectedCurrency.toUpperCase();
  const exponent = getCurrencyExponent(targetCurrency);
  const divisor = Math.pow(10, exponent);

  for (const p of payments) {
    const dateKey = p.createdAtUtc.slice(0, 10);
    const bucket = byDate.get(dateKey) ?? {
      volumeMinor: 0,
      refundMinor: 0,
      successful: 0,
      failed: 0,
      pending: 0,
      attemptsSucceeded: 0,
      attemptsFailed: 0,
      refundedPayments: 0,
    };

    if (p.currency.toUpperCase() === targetCurrency) {
      bucket.volumeMinor += p.capturedAmount;
      bucket.refundMinor += p.refundedAmount;
    }

    if (SUCCESS_PAYMENT_STATUSES.has(p.status)) {
      bucket.successful += 1;
    } else if (p.status === 'Failed') {
      bucket.failed += 1;
    } else if (PENDING_PAYMENT_STATUSES.has(p.status)) {
      bucket.pending += 1;
    }

    if (p.refundedAmount > 0) {
      bucket.refundedPayments += 1;
    }

    for (const attempt of p.attempts ?? []) {
      if (attempt.status === 'Succeeded') {
        bucket.attemptsSucceeded += 1;
      } else if (attempt.status === 'Failed') {
        bucket.attemptsFailed += 1;
      }
    }

    byDate.set(dateKey, bucket);
  }

  return Array.from(byDate.entries())
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([date, bucket]) => ({
      date,
      volumeMajor: Number((bucket.volumeMinor / divisor).toFixed(exponent)),
      refundMajor: Number((bucket.refundMinor / divisor).toFixed(exponent)),
      successful: bucket.successful,
      failed: bucket.failed,
      pending: bucket.pending,
      attemptsSucceeded: bucket.attemptsSucceeded,
      attemptsFailed: bucket.attemptsFailed,
      refundedPayments: bucket.refundedPayments,
    }));
}

export function buildStatusDistribution(payments: PaymentDto[]): StatusDistributionPoint[] {
  const counts = new Map<string, number>();
  for (const p of payments) {
    counts.set(p.status, (counts.get(p.status) ?? 0) + 1);
  }

  return Array.from(counts.entries()).map(([status, count]) => ({
    status,
    count,
    color: PAYMENT_STATUS_COLORS[status] ?? '#475569',
  }));
}

export function buildRecentActivities(
  merchants: MerchantDto[],
  payments: PaymentDto[],
  deliveries: WebhookDeliveryDto[],
  limit = 10,
): ActivityFeedItem[] {
  const events: ActivityFeedItem[] = [];

  for (const m of merchants) {
    events.push({
      id: `mrc_${m.publicId}`,
      kind: 'merchant_created',
      title: 'New merchant created',
      detail: `${m.name} (${m.publicId}) · Status: ${m.status}`,
      timestampUtc: m.createdAtUtc,
      badgeVariant: m.status === 'Active' ? 'success' : 'neutral',
    });
  }

  for (const p of payments) {
    if (p.status === 'Captured' || p.status === 'Authorized') {
      events.push({
        id: `pay_ok_${p.publicId}`,
        kind: 'payment_completed',
        title: p.status === 'Captured' ? 'Payment completed (Captured)' : 'Payment authorized',
        detail: `${p.publicId} · ${formatMinorUnits(p.amount, p.currency)}`,
        timestampUtc: p.capturedAtUtc ?? p.authorizedAtUtc ?? p.createdAtUtc,
        badgeVariant: 'success',
      });
    } else if (p.status === 'Failed') {
      events.push({
        id: `pay_fail_${p.publicId}`,
        kind: 'payment_failed',
        title: 'Payment failed',
        detail: `${p.publicId} · ${p.failureCode ?? p.failureReason ?? 'Declined'}`,
        timestampUtc: p.failedAtUtc ?? p.createdAtUtc,
        badgeVariant: 'danger',
      });
    }

    if (p.refundedAmount > 0) {
      events.push({
        id: `ref_${p.publicId}`,
        kind: 'refund_processed',
        title: 'Refund processed',
        detail: `${p.publicId} · Refunded ${formatMinorUnits(p.refundedAmount, p.currency)}`,
        timestampUtc: p.capturedAtUtc ?? p.createdAtUtc,
        badgeVariant: 'warning',
      });
    }
  }

  for (const d of deliveries) {
    const normalized = d.status.toLowerCase();
    if (['failed', 'retrying', 'deadlettered'].includes(normalized) || d.lastError) {
      events.push({
        id: `wh_${d.deliveryId}`,
        kind: 'webhook_failed',
        title: 'Webhook delivery failed',
        detail: `${d.eventType} (${d.deliveryId}) · HTTP ${d.lastResponseStatusCode ?? 'ERR'}`,
        timestampUtc: d.createdAtUtc,
        badgeVariant: 'danger',
      });
    }
  }

  return events
    .sort((a, b) => new Date(b.timestampUtc).getTime() - new Date(a.timestampUtc).getTime())
    .slice(0, limit);
}

export function mapAdminSummaryToMetrics(
  summary: AdminDashboardSummaryDto,
): DashboardSummaryMetrics {
  const volumeByCurrency: CurrencyVolumeTotal[] = (summary.volumeByCurrency ?? []).map((v) => ({
    currency: v.currency.toUpperCase(),
    capturedMinorUnits: v.capturedMinorUnits ?? 0,
    refundedMinorUnits: v.refundedMinorUnits ?? 0,
    formattedCaptured: formatMinorUnits(v.capturedMinorUnits ?? 0, v.currency),
    formattedRefunded: formatMinorUnits(v.refundedMinorUnits ?? 0, v.currency),
  }));

  return {
    totalMerchants: summary.totalMerchants ?? 0,
    merchantsHasMore: false,
    activeMerchants: summary.activeMerchants ?? 0,
    totalPayments: summary.totalPayments ?? 0,
    paymentsHasMore: false,
    successfulPayments: summary.successfulPayments ?? 0,
    failedPayments: summary.failedPayments ?? 0,
    pendingPayments: summary.pendingPayments ?? 0,
    cancelledPayments: summary.cancelledPayments ?? 0,
    refundedPaymentsCount: summary.succeededRefunds ?? 0,
    totalRefunds: summary.totalRefunds ?? 0,
    succeededRefunds: summary.succeededRefunds ?? 0,
    successRatePercent: summary.paymentSuccessRate ?? null,
    volumeByCurrency,
  };
}

export function mapAdminAnalyticsToSeries(
  analytics: AdminDashboardAnalyticsDto,
  selectedCurrency: string,
): {
  dailySeries: DailyAnalyticsPoint[];
  statusDistribution: StatusDistributionPoint[];
} {
  const targetCurrency = (selectedCurrency || analytics.selectedCurrency || '').toUpperCase();
  const exponent = targetCurrency ? getCurrencyExponent(targetCurrency) : 2;
  const divisor = Math.pow(10, exponent);

  const currencyByDate = new Map<
    string,
    { capturedMinorUnits: number; refundedMinorUnits: number }
  >();

  for (const row of analytics.dailyCurrencySeries ?? []) {
    if (targetCurrency && row.currency.toUpperCase() === targetCurrency) {
      currencyByDate.set(row.date, {
        capturedMinorUnits: row.capturedMinorUnits,
        refundedMinorUnits: row.refundedMinorUnits,
      });
    }
  }

  const dailySeries: DailyAnalyticsPoint[] = (analytics.dailySeries ?? []).map((point) => {
    const currencyPoint = currencyByDate.get(point.date);
    const volumeMinor = targetCurrency
      ? (currencyPoint?.capturedMinorUnits ?? 0)
      : point.capturedMinorUnits;
    const refundMinor = targetCurrency
      ? (currencyPoint?.refundedMinorUnits ?? 0)
      : point.refundedMinorUnits;

    return {
      date: point.date,
      volumeMajor: Number((volumeMinor / divisor).toFixed(exponent)),
      refundMajor: Number((refundMinor / divisor).toFixed(exponent)),
      successful: point.successfulPayments,
      failed: point.failedPayments,
      pending: point.pendingPayments,
      attemptsSucceeded: point.attemptSucceededCount,
      attemptsFailed: point.attemptFailedCount,
      refundedPayments: point.refundCount,
    };
  });

  const statusDistribution: StatusDistributionPoint[] = (analytics.statusDistribution ?? []).map(
    (entry) => ({
      status: entry.status,
      count: entry.count,
      color: PAYMENT_STATUS_COLORS[entry.status] ?? '#475569',
    }),
  );

  return { dailySeries, statusDistribution };
}

export function buildAdminRecentActivities(
  merchants: MerchantDto[],
  payments: AdminPaymentSummaryDto[],
  refunds: AdminRefundSummaryDto[],
  deliveries: AdminWebhookDeliverySummaryDto[],
  limit = 10,
): ActivityFeedItem[] {
  const events: ActivityFeedItem[] = [];

  for (const m of merchants) {
    events.push({
      id: `mrc_${m.publicId}`,
      kind: 'merchant_created',
      title: 'New merchant created',
      detail: `${m.name} (${m.publicId}) · Status: ${m.status}`,
      timestampUtc: m.createdAtUtc,
      badgeVariant: m.status === 'Active' ? 'success' : 'neutral',
    });
  }

  for (const p of payments) {
    if (p.status === 'Captured' || p.status === 'Authorized') {
      events.push({
        id: `pay_ok_${p.publicId}`,
        kind: 'payment_completed',
        title: p.status === 'Captured' ? 'Payment completed (Captured)' : 'Payment authorized',
        detail: `${p.merchantName} · ${p.publicId} · ${formatMinorUnits(p.amount, p.currency)}`,
        timestampUtc: p.updatedAtUtc ?? p.createdAtUtc,
        badgeVariant: 'success',
      });
    } else if (p.status === 'Failed') {
      events.push({
        id: `pay_fail_${p.publicId}`,
        kind: 'payment_failed',
        title: 'Payment failed',
        detail: `${p.merchantName} · ${p.publicId} · ${formatMinorUnits(p.amount, p.currency)}`,
        timestampUtc: p.updatedAtUtc ?? p.createdAtUtc,
        badgeVariant: 'danger',
      });
    }
  }

  for (const r of refunds) {
    if (r.status === 'Succeeded' || r.status === 'Failed' || r.status === 'Processing') {
      events.push({
        id: `ref_${r.publicId}`,
        kind: 'refund_processed',
        title: r.status === 'Succeeded' ? 'Refund processed' : `Refund ${r.status.toLowerCase()}`,
        detail: `${r.merchantName} · ${r.paymentPublicId} · ${formatMinorUnits(r.amount, r.currency)}`,
        timestampUtc: r.completedAtUtc ?? r.updatedAtUtc ?? r.createdAtUtc,
        badgeVariant: r.status === 'Failed' ? 'danger' : 'warning',
      });
    }
  }

  for (const d of deliveries) {
    const normalized = d.status.toLowerCase();
    if (['failed', 'retrying', 'deadlettered'].includes(normalized) || d.sanitizedError) {
      events.push({
        id: `wh_${d.deliveryId}`,
        kind: 'webhook_failed',
        title: 'Webhook delivery failed',
        detail: `${d.merchantName} · ${d.eventType} (${d.deliveryId}) · HTTP ${d.lastResponseStatusCode ?? 'ERR'}`,
        timestampUtc: d.lastAttemptAtUtc ?? d.createdAtUtc,
        badgeVariant: 'danger',
      });
    }
  }

  return events
    .sort((a, b) => new Date(b.timestampUtc).getTime() - new Date(a.timestampUtc).getTime())
    .slice(0, limit);
}

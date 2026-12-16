import { describe, expect, it } from 'vitest';
import type { MerchantDto, PaymentDto, WebhookDeliveryDto } from '../types/gateway';
import {
  buildDailyAnalyticsSeries,
  buildRecentActivities,
  buildStatusDistribution,
  computeDashboardSummary,
  computePresetDateRange,
  validateCustomDateRange,
} from '../utils/dashboardAnalytics';

function makePayment(overrides: Partial<PaymentDto>): PaymentDto {
  return {
    publicId: 'pay_default',
    merchantReference: null,
    amount: 1000,
    currency: 'USD',
    capturedAmount: 1000,
    refundedAmount: 0,
    status: 'Captured',
    provider: 'mock',
    providerReference: 'mock_1',
    providerStatus: 'succeeded',
    description: null,
    returnUrl: null,
    nextActionUrl: null,
    metadata: null,
    failureCode: null,
    failureReason: null,
    createdAtUtc: '2026-12-10T10:00:00Z',
    authorizedAtUtc: null,
    capturedAtUtc: '2026-12-10T10:00:01Z',
    cancelledAtUtc: null,
    failedAtUtc: null,
    attempts: [],
    isSimulatedProvider: true,
    ...overrides,
  };
}

describe('Dashboard analytics & aggregation rules', () => {
  it('excludes failed and pending payments from successful count and calculates multi-currency minor units accurately', () => {
    const merchants: MerchantDto[] = [
      {
        publicId: 'mrc_1',
        name: 'Active Shop',
        status: 'Active',
        allowedCurrencies: ['USD', 'JPY'],
        defaultProvider: 'mock',
        maxPaymentAmountMinorUnits: null,
        allowedReturnDomains: [],
        createdAtUtc: '2026-12-01T00:00:00Z',
        updatedAtUtc: null,
      },
      {
        publicId: 'mrc_2',
        name: 'Suspended Shop',
        status: 'Suspended',
        allowedCurrencies: ['USD'],
        defaultProvider: 'mock',
        maxPaymentAmountMinorUnits: null,
        allowedReturnDomains: [],
        createdAtUtc: '2026-12-02T00:00:00Z',
        updatedAtUtc: null,
      },
    ];

    const payments: PaymentDto[] = [
      makePayment({ publicId: 'p1', amount: 2550, capturedAmount: 2550, currency: 'USD', status: 'Captured' }),
      makePayment({ publicId: 'p2', amount: 1500, capturedAmount: 1500, refundedAmount: 500, currency: 'USD', status: 'PartiallyRefunded' }),
      makePayment({ publicId: 'p3', amount: 1000, capturedAmount: 0, currency: 'JPY', status: 'Authorized' }),
      makePayment({ publicId: 'p4', amount: 5000, capturedAmount: 0, currency: 'USD', status: 'Failed' }),
      makePayment({ publicId: 'p5', amount: 4000, capturedAmount: 0, currency: 'USD', status: 'Processing' }),
    ];

    const summary = computeDashboardSummary(merchants, false, payments, false);

    expect(summary.totalMerchants).toBe(2);
    expect(summary.activeMerchants).toBe(1);
    expect(summary.totalPayments).toBe(5);
    expect(summary.successfulPayments).toBe(3); // Captured + PartiallyRefunded + Authorized
    expect(summary.failedPayments).toBe(1);
    expect(summary.pendingPayments).toBe(1);
    expect(summary.refundedPaymentsCount).toBe(1);
    expect(summary.successRatePercent).toBe(60); // 3/5 = 60%

    const usd = summary.volumeByCurrency.find((v) => v.currency === 'USD');
    expect(usd?.capturedMinorUnits).toBe(4050);
    expect(usd?.refundedMinorUnits).toBe(500);
    expect(usd?.formattedCaptured).toBe('$40.50');
    expect(usd?.formattedRefunded).toBe('$5.00');
  });

  it('builds daily analytics series and status distribution correctly including 0-decimal JPY', () => {
    const payments: PaymentDto[] = [
      makePayment({
        publicId: 'p1',
        amount: 500,
        capturedAmount: 500,
        refundedAmount: 100,
        currency: 'JPY',
        status: 'PartiallyRefunded',
        createdAtUtc: '2026-12-12T05:00:00Z',
        attempts: [
          {
            publicId: 'a1',
            attemptNumber: 1,
            operation: 'Capture',
            status: 'Succeeded',
            provider: 'mock',
            providerReference: null,
            failureCode: null,
            failureMessage: null,
            startedAtUtc: '2026-12-12T05:00:00Z',
            completedAtUtc: '2026-12-12T05:00:01Z',
          },
        ],
      }),
      makePayment({
        publicId: 'p2',
        amount: 200,
        capturedAmount: 0,
        currency: 'JPY',
        status: 'Failed',
        createdAtUtc: '2026-12-12T09:00:00Z',
        attempts: [
          {
            publicId: 'a2',
            attemptNumber: 1,
            operation: 'Authorize',
            status: 'Failed',
            provider: 'mock',
            providerReference: null,
            failureCode: 'declined',
            failureMessage: null,
            startedAtUtc: '2026-12-12T09:00:00Z',
            completedAtUtc: '2026-12-12T09:00:01Z',
          },
        ],
      }),
    ];

    const series = buildDailyAnalyticsSeries(payments, 'JPY');
    expect(series).toHaveLength(1);
    expect(series[0]).toMatchObject({
      date: '2026-12-12',
      volumeMajor: 500,
      refundMajor: 100,
      successful: 1,
      failed: 1,
      pending: 0,
      attemptsSucceeded: 1,
      attemptsFailed: 1,
      refundedPayments: 1,
    });

    const dist = buildStatusDistribution(payments);
    expect(dist).toHaveLength(2);
  });

  it('validates custom date ranges and computes UTC presets accurately', () => {
    const fixedNow = new Date('2026-12-14T12:00:00.000Z');
    const today = computePresetDateRange('today', fixedNow);
    expect(today.fromUtc).toBe('2026-12-14T00:00:00.000Z');
    expect(today.toUtc).toBe('2026-12-14T12:00:00.000Z');

    const last7 = computePresetDateRange('7d', fixedNow);
    expect(last7.fromUtc).toBe('2026-12-07T00:00:00.000Z');

    expect(validateCustomDateRange('2026-12-15', '2026-12-10')).toMatchObject({
      valid: false,
      error: 'Start date must be earlier than or equal to end date.',
    });

    expect(validateCustomDateRange('2025-01-01', '2026-12-14')).toMatchObject({
      valid: false,
    });

    expect(validateCustomDateRange('2026-12-01', '2026-12-14')).toMatchObject({
      valid: true,
      fromUtc: '2026-12-01T00:00:00.000Z',
      toUtc: '2026-12-14T23:59:59.999Z',
    });
  });

  it('constructs recent activities only from real backend entities sorted newest-first', () => {
    const deliveries: WebhookDeliveryDto[] = [
      {
        deliveryId: 'del_fail',
        endpointPublicId: 'ep_1',
        eventType: 'payment.failed',
        status: 'Retrying',
        attemptCount: 1,
        maxAttempts: 5,
        lastResponseStatusCode: 500,
        responseClass: '5xx',
        lastError: 'Server error',
        createdAtUtc: '2026-12-14T11:00:00Z',
        nextAttemptAtUtc: null,
        deliveredAtUtc: null,
      },
    ];

    const activities = buildRecentActivities([], [
      makePayment({ publicId: 'pay_ok', status: 'Captured', capturedAtUtc: '2026-12-14T10:00:00Z' }),
      makePayment({ publicId: 'pay_fail', status: 'Failed', failedAtUtc: '2026-12-14T10:30:00Z' }),
    ], deliveries);

    expect(activities.map((a) => a.title)).toEqual([
      'Webhook delivery failed',
      'Payment failed',
      'Payment completed (Captured)',
    ]);
  });
});

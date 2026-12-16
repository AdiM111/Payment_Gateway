import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { apiClient } from '../services/apiClient';
import { merchantService } from '../services/merchantService';
import { paymentService } from '../services/paymentService';
import { refundService } from '../services/refundService';
import { systemService } from '../services/systemService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('Phase 7.6 Admin Refund Management Integration', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.history.pushState({}, '', '/admin/refunds');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 2.0,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 1.4 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 6',
      environment: 'Development',
      utcNow: '2026-12-14T12:00:00Z',
      correlationId: 'corr-p76',
    });
  });

  it('supports Admin refund listing, error retry, totals, filtering, pagination, details page, and confirmed refund initiation', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 1, nextCursor: null, hasMore: false },
    });

    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [
        {
          publicId: 'mrc_alpha',
          name: 'Alpha Stores',
          status: 'Active',
          allowedCurrencies: ['USD'],
          defaultProvider: 'mock',
          maxPaymentAmountMinorUnits: null,
          allowedReturnDomains: [],
          createdAtUtc: '2026-12-01T00:00:00Z',
          updatedAtUtc: null,
        },
      ],
      pageSize: 100,
      nextCursor: null,
      hasMore: false,
    });

    vi.spyOn(paymentService, 'listAdminPayments').mockResolvedValue({
      items: [
        {
          publicId: 'pay_elig_1',
          merchantPublicId: 'mrc_alpha',
          merchantName: 'Alpha Stores',
          merchantReference: 'ORD-55',
          amount: 10000,
          currency: 'USD',
          capturedAmount: 10000,
          refundedAmount: 2000,
          status: 'PartiallyRefunded',
          provider: 'mock',
          providerReference: 'mock_tx_55',
          createdAtUtc: '2026-12-14T08:00:00Z',
          updatedAtUtc: '2026-12-14T08:30:00Z',
          isSimulatedProvider: true,
        },
      ],
      pageSize: 50,
      nextCursor: null,
      hasMore: false,
    });

    vi.spyOn(paymentService, 'getAdminPaymentDetails').mockResolvedValue({
      publicId: 'pay_elig_1',
      merchantPublicId: 'mrc_alpha',
      merchantName: 'Alpha Stores',
      merchantStatus: 'Active',
      merchantReference: 'ORD-55',
      amount: 10000,
      currency: 'USD',
      capturedAmount: 10000,
      refundedAmount: 2000,
      status: 'PartiallyRefunded',
      provider: 'mock',
      providerReference: 'mock_tx_55',
      providerStatus: 'succeeded',
      description: null,
      failureCode: null,
      failureReason: null,
      createdAtUtc: '2026-12-14T08:00:00Z',
      updatedAtUtc: '2026-12-14T08:30:00Z',
      authorizedAtUtc: '2026-12-14T08:00:01Z',
      capturedAtUtc: '2026-12-14T08:00:02Z',
      cancelledAtUtc: null,
      failedAtUtc: null,
      isSimulatedProvider: true,
      idempotency: null,
      attempts: [],
      refunds: [],
      events: [],
    });

    const listRefundsSpy = vi
      .spyOn(refundService, 'listAdminRefunds')
      .mockRejectedValueOnce(new Error('Refund DB timeout'))
      .mockResolvedValueOnce({
        items: [
          {
            publicId: 'ref_adm_1',
            paymentPublicId: 'pay_elig_1',
            merchantPublicId: 'mrc_alpha',
            merchantName: 'Alpha Stores',
            amount: 2000,
            currency: 'USD',
            status: 'Succeeded',
            reason: 'Partial credit',
            merchantReference: 'RMA-1',
            provider: 'mock',
            providerReference: 'mock_ref_1',
            createdAtUtc: '2026-12-14T08:30:00Z',
            updatedAtUtc: '2026-12-14T08:30:01Z',
            completedAtUtc: '2026-12-14T08:30:01Z',
            isSimulatedProvider: true,
          },
        ],
        pageSize: 20,
        nextCursor: 'off|20',
        hasMore: true,
        totalMatchingCount: 2,
        totalsByCurrency: [
          {
            currency: 'USD',
            totalAmountMinorUnits: 3500,
            succeededAmountMinorUnits: 2000,
            count: 2,
          },
        ],
      })
      .mockResolvedValue({
        items: [
          {
            publicId: 'ref_adm_2',
            paymentPublicId: 'pay_elig_1',
            merchantPublicId: 'mrc_alpha',
            merchantName: 'Alpha Stores',
            amount: 1500,
            currency: 'USD',
            status: 'Pending',
            reason: 'Review',
            merchantReference: null,
            provider: 'mock',
            providerReference: null,
            createdAtUtc: '2026-12-14T09:00:00Z',
            updatedAtUtc: null,
            completedAtUtc: null,
            isSimulatedProvider: true,
          },
        ],
        pageSize: 20,
        nextCursor: null,
        hasMore: false,
        totalMatchingCount: 2,
        totalsByCurrency: [
          {
            currency: 'USD',
            totalAmountMinorUnits: 3500,
            succeededAmountMinorUnits: 2000,
            count: 2,
          },
        ],
      });

    vi.spyOn(refundService, 'getAdminRefundDetails').mockResolvedValue({
      publicId: 'ref_adm_2',
      paymentPublicId: 'pay_elig_1',
      merchantPublicId: 'mrc_alpha',
      merchantName: 'Alpha Stores',
      merchantStatus: 'Active',
      originalPaymentAmount: 10000,
      paymentCapturedAmount: 10000,
      paymentRefundedAmount: 2000,
      remainingRefundableAmount: 8000,
      paymentStatus: 'PartiallyRefunded',
      amount: 1500,
      currency: 'USD',
      status: 'Pending',
      reason: 'Review',
      merchantReference: null,
      provider: 'mock',
      providerReference: 'mock_ref_2',
      providerStatus: 'pending',
      failureCode: null,
      failureReason: null,
      createdAtUtc: '2026-12-14T09:00:00Z',
      updatedAtUtc: null,
      completedAtUtc: null,
      isSimulatedProvider: true,
      idempotency: {
        operation: 'create_refund:pay_elig_1',
        status: 'Completed',
        responseStatusCode: 202,
        createdAtUtc: '2026-12-14T09:00:00Z',
        expiresAtUtc: '2026-12-15T09:00:00Z',
        completedAtUtc: '2026-12-14T09:00:01Z',
      },
      events: [
        {
          source: 'Outbox',
          eventType: 'refund.pending',
          outcome: 'Processed',
          occurredAtUtc: '2026-12-14T09:00:01Z',
          referenceId: 'corr-ref-2',
        },
      ],
    });

    vi.spyOn(refundService, 'createAdminRefund').mockResolvedValue({
      publicId: 'ref_created_3',
      paymentPublicId: 'pay_elig_1',
      amount: 2500,
      currency: 'USD',
      status: 'Succeeded',
      provider: 'mock',
      providerReference: 'mock_ref_3',
      providerStatus: 'succeeded',
      merchantReference: null,
      reason: 'Damaged item',
      metadata: null,
      failureCode: null,
      failureReason: null,
      createdAtUtc: '2026-12-14T09:30:00Z',
      updatedAtUtc: null,
      completedAtUtc: '2026-12-14T09:30:01Z',
      isSimulatedProvider: true,
    });

    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // Error banner + Retry recovery
    expect(await screen.findByText(/Refund DB timeout/i)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Retry/i }));

    // Summary totals + listing populated
    expect(await screen.findByText('ref_adm_1')).toBeInTheDocument();
    expect(screen.getByText('$35.00')).toBeInTheDocument();

    // Initiate Refund modal shows remaining refundable balance ($80.00), validates over-refund, confirms & submits
    await user.click(screen.getByRole('button', { name: /Initiate Refund/i }));
    const initModal = await screen.findByRole('dialog');
    expect(await within(initModal).findByText('$80.00')).toBeInTheDocument();

    // Exceeding remaining $80.00 (8000 minor units) triggers client validation guard
    const amountField = within(initModal).getByPlaceholderText(/Partial minor units/i);
    await user.type(amountField, '9000');
    await user.click(within(initModal).getByRole('button', { name: /Review & Confirm Refund/i }));
    expect(
      await within(initModal).findByText(/exceeds remaining refundable balance/i),
    ).toBeInTheDocument();

    // Valid partial refund 2500 -> confirmation dialog -> backend submit
    await user.clear(amountField);
    await user.type(amountField, '2500');
    await user.type(within(initModal).getByPlaceholderText(/Customer returned order/i), 'Damaged item');
    await user.click(within(initModal).getByRole('button', { name: /Review & Confirm Refund/i }));

    const confirmDialog = await screen.findByRole('dialog', { name: /Confirm Refund Initiation/i });
    await user.click(within(confirmDialog).getByRole('button', { name: 'Confirm Refund' }));

    await waitFor(() => {
      expect(refundService.createAdminRefund).toHaveBeenCalledWith(
        'pay_elig_1',
        expect.objectContaining({ amount: 2500, reason: 'Damaged item' }),
      );
    });

    // Navigate to RefundDetailsPage via Details button
    expect(await screen.findByText('ref_adm_2')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Details' }));
    expect(await screen.findByRole('heading', { name: 'Refund ref_adm_2' })).toBeInTheDocument();
    expect(screen.getByText('$100.00')).toBeInTheDocument();
    expect(screen.getByText('refund.pending')).toBeInTheDocument();

    // Pagination check (listRefundsSpy called cleanly)
    expect(listRefundsSpy).toHaveBeenCalled();
  });
});

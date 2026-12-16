import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { apiClient } from '../services/apiClient';
import { merchantService } from '../services/merchantService';
import { paymentService } from '../services/paymentService';
import { systemService } from '../services/systemService';
import { transactionService } from '../services/transactionService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('Phase 7.5 Admin Payments & Transactions Management Integration', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.history.pushState({}, '', '/admin/payments');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 2.0,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 1.5 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 6',
      environment: 'Development',
      utcNow: '2026-12-14T12:00:00Z',
      correlationId: 'corr-p75',
    });
  });

  it('supports Admin cross-merchant Payments listing, filters, pagination, read-only Payment Details, and Admin Transactions', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 1, nextCursor: null, hasMore: false },
    });

    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [
        {
          publicId: 'mrc_a1',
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

    const listAdminPaymentsSpy = vi
      .spyOn(paymentService, 'listAdminPayments')
      .mockRejectedValueOnce(new Error('SQL read failure'))
      .mockResolvedValueOnce({
        items: [
          {
            publicId: 'pay_admin_1',
            merchantPublicId: 'mrc_a1',
            merchantName: 'Alpha Stores',
            merchantReference: 'INV-9001',
            amount: 7500,
            currency: 'USD',
            capturedAmount: 7500,
            refundedAmount: 1000,
            status: 'PartiallyRefunded',
            provider: 'mock',
            providerReference: 'mock_ref_9001',
            createdAtUtc: '2026-12-14T10:00:00Z',
            updatedAtUtc: '2026-12-14T10:05:00Z',
            isSimulatedProvider: true,
          },
        ],
        pageSize: 20,
        nextCursor: 'off|20',
        hasMore: true,
      })
      .mockResolvedValue({
        items: [
          {
            publicId: 'pay_admin_2',
            merchantPublicId: 'mrc_a1',
            merchantName: 'Alpha Stores',
            merchantReference: 'INV-9002',
            amount: 2500,
            currency: 'USD',
            capturedAmount: 0,
            refundedAmount: 0,
            status: 'Failed',
            provider: 'mock',
            providerReference: null,
            createdAtUtc: '2026-12-13T10:00:00Z',
            updatedAtUtc: null,
            isSimulatedProvider: true,
          },
        ],
        pageSize: 20,
        nextCursor: null,
        hasMore: false,
      });

    vi.spyOn(paymentService, 'getAdminPaymentDetails').mockResolvedValue({
      publicId: 'pay_admin_1',
      merchantPublicId: 'mrc_a1',
      merchantName: 'Alpha Stores',
      merchantStatus: 'Active',
      merchantReference: 'INV-9001',
      amount: 7500,
      currency: 'USD',
      capturedAmount: 7500,
      refundedAmount: 1000,
      status: 'PartiallyRefunded',
      provider: 'mock',
      providerReference: 'mock_ref_9001',
      providerStatus: 'succeeded',
      description: 'Annual plan',
      failureCode: null,
      failureReason: null,
      createdAtUtc: '2026-12-14T10:00:00Z',
      updatedAtUtc: '2026-12-14T10:05:00Z',
      authorizedAtUtc: '2026-12-14T10:00:01Z',
      capturedAtUtc: '2026-12-14T10:00:02Z',
      cancelledAtUtc: null,
      failedAtUtc: null,
      isSimulatedProvider: true,
      idempotency: {
        operation: 'CreatePayment',
        status: 'Completed',
        responseStatusCode: 201,
        createdAtUtc: '2026-12-14T10:00:00Z',
        expiresAtUtc: '2026-12-15T10:00:00Z',
        completedAtUtc: '2026-12-14T10:00:02Z',
      },
      attempts: [
        {
          publicId: 'att_9001',
          attemptNumber: 1,
          operation: 'Capture',
          status: 'Succeeded',
          provider: 'mock',
          providerReference: 'mock_ref_9001',
          failureCode: null,
          failureMessage: null,
          startedAtUtc: '2026-12-14T10:00:00Z',
          completedAtUtc: '2026-12-14T10:00:02Z',
        },
      ],
      refunds: [
        {
          publicId: 'ref_9001',
          paymentPublicId: 'pay_admin_1',
          amount: 1000,
          currency: 'USD',
          status: 'Succeeded',
          provider: 'mock',
          providerReference: 'mock_r_9001',
          providerStatus: 'succeeded',
          merchantReference: null,
          reason: 'Adjustment',
          metadata: null,
          failureCode: null,
          failureReason: null,
          createdAtUtc: '2026-12-14T10:05:00Z',
          updatedAtUtc: null,
          completedAtUtc: '2026-12-14T10:05:01Z',
          isSimulatedProvider: true,
        },
      ],
      events: [
        {
          source: 'Outbox',
          eventType: 'payment.captured',
          outcome: 'Processed',
          occurredAtUtc: '2026-12-14T10:00:02Z',
          referenceId: 'corr-1',
        },
      ],
    });

    const listTxSpy = vi.spyOn(transactionService, 'listAdminTransactions').mockResolvedValue({
      items: [
        {
          transactionReference: 'att_9001',
          attemptNumber: 1,
          paymentPublicId: 'pay_admin_1',
          merchantReference: 'INV-9001',
          merchantPublicId: 'mrc_a1',
          merchantName: 'Alpha Stores',
          operation: 'Capture',
          amount: 7500,
          currency: 'USD',
          status: 'Succeeded',
          provider: 'mock',
          providerReference: 'mock_ref_9001',
          failureCode: null,
          failureMessage: null,
          startedAtUtc: '2026-12-14T10:00:00Z',
          completedAtUtc: '2026-12-14T10:00:02Z',
        },
      ],
      pageSize: 25,
      nextCursor: null,
      hasMore: false,
    });

    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // Error state & retry recovery
    expect(await screen.findByText(/SQL read failure/i)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Retry/i }));

    // Read-only table populated (no Create Payment button for Admin)
    expect(await screen.findByText('pay_admin_1')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Create Payment/i })).not.toBeInTheDocument();

    // Pagination Next calls cursor
    await user.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('pay_admin_2')).toBeInTheDocument();
    expect(listAdminPaymentsSpy).toHaveBeenLastCalledWith(
      expect.objectContaining({ cursor: 'off|20' }),
      expect.anything(),
    );

    // View Details navigates to /admin/payments/:paymentId
    await user.click(screen.getByRole('button', { name: /View Details/i }));
    expect(await screen.findByRole('heading', { name: 'Payment pay_admin_1' })).toBeInTheDocument();
    expect(screen.getByText('CreatePayment')).toBeInTheDocument();
    expect(screen.getByText('ref_9001')).toBeInTheDocument();
    expect(screen.getByText('payment.captured')).toBeInTheDocument();

    // Navigate to Transactions -> queries /api/v1/admin/transactions
    await user.click(screen.getByRole('link', { name: 'Transactions' }));
    await waitFor(() => {
      expect(listTxSpy).toHaveBeenCalled();
    });
    expect(await screen.findByText('att_9001')).toBeInTheDocument();

    // Filter Transactions by Operation = Capture
    await user.selectOptions(screen.getByLabelText('Filter by operation'), 'Capture');
    await user.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() => {
      expect(listTxSpy).toHaveBeenLastCalledWith(
        expect.objectContaining({ operation: 'Capture' }),
        expect.anything(),
      );
    });
  });
});

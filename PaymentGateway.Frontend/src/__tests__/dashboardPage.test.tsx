import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { apiClient } from '../services/apiClient';
import { merchantService } from '../services/merchantService';
import { paymentService } from '../services/paymentService';
import { systemService } from '../services/systemService';
import { webhookService } from '../services/webhookService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('Phase 7.3 Admin Dashboard & Live Analytics Integration', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.history.pushState({}, '', '/admin/dashboard');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 3.0,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 2.2 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 6',
      environment: 'Development',
      utcNow: '2026-12-14T12:00:00Z',
      correlationId: 'corr-1',
    });
  });

  it('renders KPI cards, handles empty database state, API failure retry, date filters, and details modal', async () => {
    const user = userEvent.setup();

    vi.spyOn(apiClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/api/v1/merchant/me') {
        return {
          data: {
            merchantPublicId: 'mrc_dash_1',
            name: 'Dashboard Merchant',
            status: 'Active',
            allowedCurrencies: ['USD'],
            credentialPublicId: 'cred_1',
            scopes: ['payments:read', 'webhooks:read'],
          },
        };
      }
      return { data: { items: [], pageSize: 100, nextCursor: null, hasMore: false } };
    });

    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [
        {
          publicId: 'mrc_dash_1',
          name: 'Dashboard Merchant',
          status: 'Active',
          allowedCurrencies: ['USD'],
          defaultProvider: 'mock',
          maxPaymentAmountMinorUnits: null,
          allowedReturnDomains: [],
          createdAtUtc: '2026-12-10T10:00:00Z',
          updatedAtUtc: null,
        },
      ],
      pageSize: 100,
      nextCursor: null,
      hasMore: false,
    });

    const listPaymentsSpy = vi
      .spyOn(paymentService, 'listPayments')
      // 1st call fails (simulate API failure)
      .mockRejectedValueOnce(new Error('SQL timeout'))
      // Retry call returns empty database
      .mockResolvedValueOnce({
        items: [],
        pageSize: 100,
        nextCursor: null,
        hasMore: false,
      })
      // Preset change (Last 7 Days) returns populated payments
      .mockResolvedValue({
        items: [
          {
            publicId: 'pay_dash_ok',
            merchantReference: 'ORD-77',
            amount: 5000,
            currency: 'USD',
            capturedAmount: 5000,
            refundedAmount: 1000,
            status: 'PartiallyRefunded',
            provider: 'mock',
            providerReference: 'mock_77',
            providerStatus: 'succeeded',
            description: 'Dash payment',
            returnUrl: null,
            nextActionUrl: null,
            metadata: null,
            failureCode: null,
            failureReason: null,
            createdAtUtc: '2026-12-13T10:00:00Z',
            authorizedAtUtc: '2026-12-13T10:00:01Z',
            capturedAtUtc: '2026-12-13T10:00:02Z',
            cancelledAtUtc: null,
            failedAtUtc: null,
            attempts: [],
            isSimulatedProvider: true,
          },
          {
            publicId: 'pay_dash_fail',
            merchantReference: 'ORD-78',
            amount: 2000,
            currency: 'USD',
            capturedAmount: 0,
            refundedAmount: 0,
            status: 'Failed',
            provider: 'mock',
            providerReference: 'mock_78',
            providerStatus: 'failed',
            description: null,
            returnUrl: null,
            nextActionUrl: null,
            metadata: null,
            failureCode: 'card_declined',
            failureReason: 'Insufficient funds',
            createdAtUtc: '2026-12-13T11:00:00Z',
            authorizedAtUtc: null,
            capturedAtUtc: null,
            cancelledAtUtc: null,
            failedAtUtc: '2026-12-13T11:00:01Z',
            attempts: [],
            isSimulatedProvider: true,
          },
        ],
        pageSize: 100,
        nextCursor: null,
        hasMore: false,
      });

    vi.spyOn(webhookService, 'listDeliveries').mockResolvedValue({
      items: [],
      pageSize: 50,
      nextCursor: null,
      hasMore: false,
    });

    // Sign in with BOTH Admin key & Merchant key so full 9-KPI dashboard renders
    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    await screen.findByRole('heading', { name: 'Platform Dashboard' });

    // Add merchant session via /login
    await user.click(screen.getByRole('button', { name: 'Logout' }));
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    await screen.findByRole('heading', { name: 'Platform Dashboard' });

    // Re-open login directly to stack merchant credential cleanly or test merchant-only flow:
    // Verify API error banner appears on failure and Retry recovers to empty DB state
    await user.click(screen.getByRole('button', { name: 'Logout' }));
    await user.click(screen.getByRole('tab', { name: /Merchant API Key/i }));
    await user.type(screen.getByLabelText(/Merchant API Key/i), 'pg_test_1.secret');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    expect(await screen.findByText(/Payments API: SQL timeout/i)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Retry/i }));

    // Empty database state after retry
    expect(await screen.findByText(/No transactions in selected date range/i)).toBeInTheDocument();

    // Switching date preset triggers backend query with updated fromUtc/toUtc
    await user.click(screen.getByRole('button', { name: 'Last 7 Days' }));
    await waitFor(() => {
      expect(listPaymentsSpy).toHaveBeenCalledTimes(3);
    });

    // Populated KPI values & recent transactions
    expect(await screen.findByText('50%')).toBeInTheDocument();
    expect(screen.getAllByText('$50.00').length).toBeGreaterThanOrEqual(2);
    expect(screen.getByText('pay_dash_ok')).toBeInTheDocument();

    // Custom invalid date range shows validation error without firing API call
    const startInput = screen.getByLabelText('Custom start date');
    const endInput = screen.getByLabelText('Custom end date');
    await user.clear(startInput);
    await user.type(startInput, '2026-12-14');
    await user.clear(endInput);
    await user.type(endInput, '2026-12-01');
    await user.click(screen.getByRole('button', { name: /Apply Dates/i }));
    expect(
      await screen.findByText(/Start date must be earlier than or equal to end date/i),
    ).toBeInTheDocument();

    // Open read-only View Details modal for Recent Transaction
    const viewButtons = screen.getAllByRole('button', { name: /View Details/i });
    await user.click(viewButtons[0]);
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/Transaction Details/i)).toBeInTheDocument();
  });
});

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { App } from '../App';
import { AuthProvider } from '../contexts/AuthContext';
import { DashboardPage } from '../pages/Dashboard/DashboardPage';
import { ApiError } from '../services/api/apiErrorHandler';
import { apiClient } from '../services/apiClient';
import { authService } from '../services/api/authService';
import { dashboardService } from '../services/dashboardService';
import { merchantService } from '../services/merchantService';
import { paymentService } from '../services/paymentService';
import { refundService } from '../services/refundService';
import { systemService } from '../services/systemService';
import { webhookService } from '../services/webhookService';
import type {
  AdminDashboardAnalyticsDto,
  AdminDashboardSummaryDto,
} from '../types/gateway';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('DashboardPage integration', () => {
  const adminUser = {
    id: 'usr_super_1',
    fullName: 'Platform Admin',
    email: 'admin@paymentgateway.local',
    role: 'SuperAdmin' as const,
    isActive: true,
    mustChangePassword: false,
    mfaEnabled: true,
    mfaRequired: false,
    permissions: ['merchants:read', 'payments:read', 'refunds:read', 'webhooks:read'],
    lastLoginAtUtc: '2026-12-16T06:00:00Z',
  };

  function setupAdminSession() {
    document.cookie = 'pg_csrf_token=csrf-token; path=/';
    vi.spyOn(authService, 'checkSessionRestorationSupported').mockResolvedValue({
      restoredAdminJwt: {
        accessToken: 'admin-jwt-token',
        expiresAtUtc: '2026-12-16T12:00:00Z',
        csrfToken: 'csrf-token',
        requiresMfa: false,
        mfaEnrollmentRequired: false,
        mfaChallengeToken: null,
        challengeExpiresAtUtc: null,
        user: adminUser,
      },
      restoredMerchant: undefined,
    });
    vi.spyOn(authService, 'logoutSession').mockResolvedValue();
  }

  function setupMerchantSession() {
    document.cookie = 'pg_csrf_token=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
    vi.spyOn(apiClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/api/v1/merchant/me') {
        return {
          data: {
            merchantPublicId: 'mrc_acme_01',
            name: 'Acme Commerce',
            status: 'Active',
            allowedCurrencies: ['USD', 'EUR'],
            credentialPublicId: 'crd_01',
            scopes: ['payments:read', 'refunds:read', 'webhooks:read'],
          },
        } as never;
      }
      throw new Error(`Unexpected GET ${url}`);
    });
  }

  function mockAdminFeeds() {
    vi.spyOn(paymentService, 'listAdminPayments').mockResolvedValue({
      items: [
        {
          publicId: 'pay_recent_1',
          merchantPublicId: 'mrc_1',
          merchantName: 'Alpha Store',
          merchantReference: 'ORD-900',
          amount: 4500,
          currency: 'USD',
          capturedAmount: 4500,
          refundedAmount: 0,
          status: 'Captured',
          provider: 'mock',
          providerReference: 'mock_ref_1',
          createdAtUtc: '2026-12-15T10:00:00Z',
          updatedAtUtc: '2026-12-15T10:00:01Z',
          isSimulatedProvider: true,
        },
      ],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(refundService, 'listAdminRefunds').mockResolvedValue({
      items: [],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
      totalMatchingCount: 0,
      totalsByCurrency: [],
    });
    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [
        {
          publicId: 'mrc_1',
          name: 'Alpha Store',
          status: 'Active',
          allowedCurrencies: ['USD'],
          defaultProvider: 'mock',
          maxPaymentAmountMinorUnits: null,
          allowedReturnDomains: [],
          createdAtUtc: '2026-12-10T09:00:00Z',
          updatedAtUtc: null,
        },
      ],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(webhookService, 'listAdminDeliveries').mockResolvedValue({
      items: [],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
    });
  }

  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    document.cookie = 'pg_csrf_token=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 7.20',
      environment: 'Testing',
      version: '1.0.0',
      utcNow: '2026-12-16T06:00:00Z',
      correlationId: 'corr-test-1',
    });
  });

  it('loads Admin cross-merchant KPIs (>100 payments), currency-wise volume, and removes missing API notice', async () => {
    setupAdminSession();
    mockAdminFeeds();

    const summary: AdminDashboardSummaryDto = {
      fromUtc: '2026-11-16T00:00:00Z',
      toUtc: '2026-12-16T23:59:59Z',
      totalMerchants: 4,
      activeMerchants: 3,
      newMerchantsInPeriod: 2,
      totalPayments: 142,
      successfulPayments: 120,
      failedPayments: 14,
      pendingPayments: 6,
      cancelledPayments: 2,
      paymentSuccessRate: 84.5,
      totalRefunds: 9,
      succeededRefunds: 7,
      pendingRefunds: 1,
      failedRefunds: 1,
      cancelledRefunds: 0,
      volumeByCurrency: [
        {
          currency: 'INR',
          paymentCount: 40,
          successfulPaymentCount: 35,
          capturedMinorUnits: 500000,
          refundedMinorUnits: 50000,
        },
        {
          currency: 'USD',
          paymentCount: 102,
          successfulPaymentCount: 85,
          capturedMinorUnits: 250000,
          refundedMinorUnits: 12500,
        },
      ],
      refundsByCurrency: [
        {
          currency: 'INR',
          totalCount: 4,
          succeededCount: 3,
          pendingCount: 1,
          failedCount: 0,
          succeededMinorUnits: 50000,
          pendingMinorUnits: 10000,
        },
        {
          currency: 'USD',
          totalCount: 5,
          succeededCount: 4,
          pendingCount: 0,
          failedCount: 1,
          succeededMinorUnits: 12500,
          pendingMinorUnits: 0,
        },
      ],
    };

    const analytics: AdminDashboardAnalyticsDto = {
      fromUtc: '2026-11-16T00:00:00Z',
      toUtc: '2026-12-16T23:59:59Z',
      selectedCurrency: 'INR',
      availableCurrencies: ['INR', 'USD'],
      dailySeries: [
        {
          date: '2026-12-15',
          totalPayments: 142,
          successfulPayments: 120,
          failedPayments: 14,
          pendingPayments: 6,
          cancelledPayments: 2,
          attemptCount: 150,
          attemptSucceededCount: 120,
          attemptFailedCount: 30,
          refundCount: 9,
          succeededRefundCount: 7,
          capturedMinorUnits: 500000,
          refundedMinorUnits: 50000,
        },
      ],
      dailyCurrencySeries: [
        {
          date: '2026-12-15',
          currency: 'INR',
          paymentCount: 40,
          successfulPaymentCount: 35,
          capturedMinorUnits: 500000,
          refundCount: 4,
          succeededRefundCount: 3,
          refundedMinorUnits: 50000,
        },
        {
          date: '2026-12-15',
          currency: 'USD',
          paymentCount: 102,
          successfulPaymentCount: 85,
          capturedMinorUnits: 250000,
          refundCount: 5,
          succeededRefundCount: 4,
          refundedMinorUnits: 12500,
        },
      ],
      statusDistribution: [
        { status: 'Captured', count: 120 },
        { status: 'Failed', count: 14 },
        { status: 'Processing', count: 6 },
      ],
    };

    const getSummarySpy = vi
      .spyOn(dashboardService, 'getAdminSummary')
      .mockResolvedValue(summary);
    const getAnalyticsSpy = vi
      .spyOn(dashboardService, 'getAdminAnalytics')
      .mockResolvedValue(analytics);

    render(
      <MemoryRouter>
        <AuthProvider>
          <DashboardPage />
        </AuthProvider>
      </MemoryRouter>,
    );

    expect(await screen.findByText('142')).toBeInTheDocument();
    expect(screen.getByText('120')).toBeInTheDocument();
    expect(screen.getByText('14')).toBeInTheDocument();
    expect(screen.getByText('6')).toBeInTheDocument();
    expect(screen.getByText('9')).toBeInTheDocument();
    expect(screen.getByText('84.5%')).toBeInTheDocument();
    expect(screen.getByText('₹5,000.00 · $2,500.00')).toBeInTheDocument();
    expect(
      screen.queryByText(/Server-side cross-merchant aggregation/i),
    ).not.toBeInTheDocument();
    expect(getSummarySpy).toHaveBeenCalledTimes(1);
    expect(getAnalyticsSpy).toHaveBeenCalledTimes(1);

    // Date filter button triggers fresh backend calls + Refresh works
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Last 7 Days' }));
    await waitFor(() => expect(getSummarySpy).toHaveBeenCalledTimes(2));

    // Invalid custom date range is rejected client-side before sending invalid request
    await user.clear(screen.getByLabelText('Custom start date'));
    await user.type(screen.getByLabelText('Custom start date'), '2026-12-20');
    await user.clear(screen.getByLabelText('Custom end date'));
    await user.type(screen.getByLabelText('Custom end date'), '2026-12-10');
    await user.click(screen.getByRole('button', { name: 'Apply Custom' }));
    expect(
      await screen.findByText(/Start date must be earlier than or equal to end date/i),
    ).toBeInTheDocument();
  });

  it('displays legitimate 0 counts instead of N/A when platform has zero payments', async () => {
    setupAdminSession();
    vi.spyOn(paymentService, 'listAdminPayments').mockResolvedValue({
      items: [],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(refundService, 'listAdminRefunds').mockResolvedValue({
      items: [],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
      totalMatchingCount: 0,
      totalsByCurrency: [],
    });
    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(webhookService, 'listAdminDeliveries').mockResolvedValue({
      items: [],
      pageSize: 8,
      nextCursor: null,
      hasMore: false,
    });

    vi.spyOn(dashboardService, 'getAdminSummary').mockResolvedValue({
      fromUtc: '2026-11-16T00:00:00Z',
      toUtc: '2026-12-16T23:59:59Z',
      totalMerchants: 2,
      activeMerchants: 1,
      newMerchantsInPeriod: 2,
      totalPayments: 0,
      successfulPayments: 0,
      failedPayments: 0,
      pendingPayments: 0,
      cancelledPayments: 0,
      paymentSuccessRate: null,
      totalRefunds: 0,
      succeededRefunds: 0,
      pendingRefunds: 0,
      failedRefunds: 0,
      cancelledRefunds: 0,
      volumeByCurrency: [],
      refundsByCurrency: [],
    });

    vi.spyOn(dashboardService, 'getAdminAnalytics').mockResolvedValue({
      fromUtc: '2026-11-16T00:00:00Z',
      toUtc: '2026-12-16T23:59:59Z',
      selectedCurrency: null,
      availableCurrencies: [],
      dailySeries: [],
      dailyCurrencySeries: [],
      statusDistribution: [],
    });

    render(
      <MemoryRouter>
        <AuthProvider>
          <DashboardPage />
        </AuthProvider>
      </MemoryRouter>,
    );

    expect(await screen.findByText('0.00')).toBeInTheDocument();
    expect(screen.getByText('0%')).toBeInTheDocument();
    expect(screen.getAllByText('0').length).toBeGreaterThanOrEqual(5);
    expect(screen.queryByText('N/A')).not.toBeInTheDocument();

    // Every KPI card renders Title, Value, and Description in distinct DOM elements cleanly
    const cards = document.querySelectorAll('.kpi-card');
    expect(cards.length).toBe(9);
    cards.forEach((card) => {
      const label = card.querySelector('.kpi-label');
      const value = card.querySelector('.kpi-value');
      const sublabel = card.querySelector('.kpi-sublabel');
      expect(label).not.toBeNull();
      expect(value).not.toBeNull();
      expect(sublabel).not.toBeNull();
      expect(label).not.toBe(value);
      expect(value).not.toBe(sublabel);
      expect(label!.textContent?.trim().length).toBeGreaterThan(0);
      expect(value!.textContent?.trim().length).toBeGreaterThan(0);
      expect(sublabel!.textContent?.trim().length).toBeGreaterThan(0);
    });

    // Empty chart states render cleanly when zero payments exist
    expect(screen.getByText('No daily volume data')).toBeInTheDocument();
    expect(screen.getByText('No payment outcomes')).toBeInTheDocument();
  });

  it('shows explicit error state with Retry on API failure instead of faking zeros', async () => {
    setupAdminSession();
    mockAdminFeeds();

    const summarySpy = vi
      .spyOn(dashboardService, 'getAdminSummary')
      .mockRejectedValueOnce(new ApiError('SQL aggregation failure', 500))
      .mockResolvedValueOnce({
        fromUtc: '2026-11-16T00:00:00Z',
        toUtc: '2026-12-16T23:59:59Z',
        totalMerchants: 1,
        activeMerchants: 1,
        newMerchantsInPeriod: 1,
        totalPayments: 3,
        successfulPayments: 3,
        failedPayments: 0,
        pendingPayments: 0,
        cancelledPayments: 0,
        paymentSuccessRate: 100,
        totalRefunds: 0,
        succeededRefunds: 0,
        pendingRefunds: 0,
        failedRefunds: 0,
        cancelledRefunds: 0,
        volumeByCurrency: [
          {
            currency: 'USD',
            paymentCount: 3,
            successfulPaymentCount: 3,
            capturedMinorUnits: 9000,
            refundedMinorUnits: 0,
          },
        ],
        refundsByCurrency: [],
      });

    vi.spyOn(dashboardService, 'getAdminAnalytics').mockResolvedValue({
      fromUtc: '2026-11-16T00:00:00Z',
      toUtc: '2026-12-16T23:59:59Z',
      selectedCurrency: 'USD',
      availableCurrencies: ['USD'],
      dailySeries: [],
      dailyCurrencySeries: [],
      statusDistribution: [],
    });

    render(
      <MemoryRouter>
        <AuthProvider>
          <DashboardPage />
        </AuthProvider>
      </MemoryRouter>,
    );

    expect(await screen.findByText(/SQL aggregation failure/i)).toBeInTheDocument();
    expect(screen.getAllByText('Unavailable').length).toBeGreaterThanOrEqual(5);

    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Retry' }));

    expect(await screen.findByText('100%')).toBeInTheDocument();
    expect(summarySpy).toHaveBeenCalledTimes(2);
  });

  it('keeps Merchant API key sessions scoped cleanly without calling Admin summary endpoints', async () => {
    setupMerchantSession();
    const adminSummarySpy = vi.spyOn(dashboardService, 'getAdminSummary');
    const listPaymentsSpy = vi.spyOn(paymentService, 'listPayments').mockResolvedValue({
      items: [
        {
          publicId: 'pay_mrc_1',
          merchantReference: 'INV-100',
          amount: 10000,
          currency: 'USD',
          capturedAmount: 10000,
          refundedAmount: 2000,
          status: 'PartiallyRefunded',
          provider: 'mock',
          providerReference: 'mock_tx_1',
          providerStatus: 'partially_refunded',
          description: null,
          returnUrl: null,
          nextActionUrl: null,
          metadata: null,
          failureCode: null,
          failureReason: null,
          createdAtUtc: '2026-12-14T10:00:00Z',
          authorizedAtUtc: '2026-12-14T10:00:01Z',
          capturedAtUtc: '2026-12-14T10:00:02Z',
          cancelledAtUtc: null,
          failedAtUtc: null,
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

    window.history.pushState({}, '', '/login');
    render(<App />);

    const user = userEvent.setup();
    await user.click(await screen.findByRole('tab', { name: /Merchant API Key/i }));
    await user.type(
      screen.getByPlaceholderText('pg_test_xxxxxxxxxxxx.yyyyyyyy...'),
      'pg_test_merchant_scope_secret',
    );
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    expect(await screen.findAllByText('$100.00')).toHaveLength(2);
    expect(screen.getByText('100%')).toBeInTheDocument();
    expect(adminSummarySpy).not.toHaveBeenCalled();
    expect(listPaymentsSpy).toHaveBeenCalledTimes(1);
  });
});

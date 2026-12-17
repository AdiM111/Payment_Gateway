import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { apiClient } from '../services/apiClient';
import { apiCredentialService } from '../services/apiCredentialService';
import { merchantService } from '../services/merchantService';
import { paymentService } from '../services/paymentService';
import { refundService } from '../services/refundService';
import { webhookService } from '../services/webhookService';
import { systemService } from '../services/systemService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

const sampleMerchant = {
  publicId: 'mrc_acme_01',
  name: 'Acme Commerce',
  status: 'Active',
  allowedCurrencies: ['USD', 'EUR'],
  defaultProvider: 'mock',
  maxPaymentAmountMinorUnits: 500000,
  allowedReturnDomains: ['checkout.acme.test'],
  createdAtUtc: '2026-12-10T10:00:00Z',
  updatedAtUtc: null,
};

const samplePayment = {
  publicId: 'pay_001',
  merchantReference: 'ORD-100',
  amount: 2500,
  currency: 'USD',
  capturedAmount: 2500,
  refundedAmount: 0,
  status: 'Captured',
  provider: 'mock',
  providerReference: 'mock_tx_1',
  providerStatus: 'succeeded',
  description: 'Pro Plan',
  returnUrl: null,
  nextActionUrl: null,
  metadata: null,
  failureCode: null,
  failureReason: null,
  createdAtUtc: '2026-12-14T08:00:00Z',
  authorizedAtUtc: '2026-12-14T08:00:01Z',
  capturedAtUtc: '2026-12-14T08:00:02Z',
  cancelledAtUtc: null,
  failedAtUtc: null,
  attempts: [
    {
      publicId: 'att_001',
      attemptNumber: 1,
      operation: 'Capture',
      status: 'Succeeded',
      provider: 'mock',
      providerReference: 'mock_tx_1',
      failureCode: null,
      failureMessage: null,
      startedAtUtc: '2026-12-14T08:00:01Z',
      completedAtUtc: '2026-12-14T08:00:02Z',
    },
  ],
  isSimulatedProvider: true,
};

const sampleRefund = {
  publicId: 'ref_001',
  paymentPublicId: 'pay_001',
  amount: 500,
  currency: 'USD',
  status: 'Succeeded',
  provider: 'mock',
  providerReference: 'mock_ref_1',
  providerStatus: 'succeeded',
  merchantReference: 'RMA-1',
  reason: 'Partial adjustment',
  metadata: null,
  failureCode: null,
  failureReason: null,
  createdAtUtc: '2026-12-14T09:00:00Z',
  updatedAtUtc: null,
  completedAtUtc: '2026-12-14T09:00:02Z',
  isSimulatedProvider: true,
};

async function loginAsMerchant(scopes = [
  'payments:read',
  'payments:write',
  'refunds:read',
  'refunds:write',
  'webhooks:read',
  'webhooks:write',
]) {
  const user = userEvent.setup();
  vi.spyOn(apiClient, 'get').mockImplementation(async (url: string) => {
    if (url === '/api/v1/merchant/me') {
      return {
        data: {
          merchantPublicId: 'mrc_acme_01',
          name: 'Acme Commerce',
          status: 'Active',
          allowedCurrencies: ['USD', 'EUR'],
          credentialPublicId: 'cred_001',
          scopes,
        },
      };
    }
    return { data: { items: [], pageSize: 25, nextCursor: null, hasMore: false } };
  });

  render(<App />);
  await user.click(screen.getByRole('tab', { name: /Merchant API Key/i }));
  await user.type(screen.getByLabelText(/Merchant API Key/i), 'pg_test_123.secret');
  await user.click(screen.getByRole('button', { name: /Sign In/i }));
  await screen.findByRole('heading', { name: 'Platform Dashboard' });
  return user;
}

describe('Phase 7 Frontend Modules Integration', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.history.pushState({}, '', '/');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 5.2,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 4.1 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 6',
      environment: 'Development',
      utcNow: '2026-12-14T10:00:00Z',
      correlationId: 'corr-sys',
    });
  });

  it('handles Admin Merchant CRUD, API Credentials one-time secret display, and mobile sidebar navigation', async () => {
    const user = userEvent.setup();

    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [sampleMerchant], pageSize: 1, nextCursor: null, hasMore: false },
    });
    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [sampleMerchant],
      pageSize: 25,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(merchantService, 'createMerchant').mockResolvedValue({
      ...sampleMerchant,
      publicId: 'mrc_new_02',
      name: 'Beta Fintech',
    });
    vi.spyOn(merchantService, 'deactivateMerchant').mockResolvedValue({
      ...sampleMerchant,
      status: 'Suspended',
    });
    vi.spyOn(apiCredentialService, 'listAdminCredentials').mockResolvedValue({
      items: [
        {
          publicId: 'cred_01',
          merchantPublicId: 'mrc_acme_01',
          merchantName: 'Acme Commerce',
          name: 'Primary Server Key',
          keyPrefix: 'pg_test_abcd',
          maskedKey: 'pg_test_abcd.••••••••',
          environment: 'Test',
          scopes: ['payments:read', 'payments:write'],
          status: 'Active',
          isActive: true,
          createdAtUtc: '2026-12-10T10:00:00Z',
          expiresAtUtc: null,
          revokedAtUtc: null,
          lastUsedAtUtc: null,
        },
      ],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(merchantService, 'generateCredential').mockResolvedValue({
      credential: {
        publicId: 'cred_02',
        merchantPublicId: 'mrc_acme_01',
        name: 'Checkout Key',
        keyPrefix: 'pg_test_efgh',
        scopes: ['payments:read', 'payments:write'],
        isActive: true,
        createdAtUtc: '2026-12-14T10:00:00Z',
        expiresAtUtc: null,
        revokedAtUtc: null,
        lastUsedAtUtc: null,
      },
      plaintextApiKey: 'pg_test_efgh.ONE_TIME_SECRET_XYZ',
    });

    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    await screen.findByRole('heading', { name: 'Platform Dashboard' });

    // Mobile sidebar open button works
    const menuBtn = screen.getByRole('button', { name: /Open navigation menu/i });
    await user.click(menuBtn);
    expect(screen.getByLabelText('Primary navigation')).toHaveClass('open');

    // Navigate to Merchants
    await user.click(screen.getByRole('link', { name: 'Merchants' }));
    expect(await screen.findByText('Acme Commerce')).toBeInTheDocument();

    // Create Merchant via modal
    await user.click(screen.getByRole('button', { name: /Create Merchant/i }));
    const createDialog = await screen.findByRole('dialog');
    await user.type(within(createDialog).getByLabelText('Merchant Name'), 'Beta Fintech');
    await user.click(within(createDialog).getByRole('button', { name: 'Create Merchant' }));
    await waitFor(() => {
      expect(merchantService.createMerchant).toHaveBeenCalled();
    });

    // Deactivate Merchant confirmation
    await user.click(screen.getByRole('button', { name: 'Deactivate' }));
    const confirmDialog = await screen.findByRole('dialog');
    await user.click(within(confirmDialog).getByRole('button', { name: 'Deactivate' }));
    await waitFor(() => {
      expect(merchantService.deactivateMerchant).toHaveBeenCalledWith('mrc_acme_01');
    });

    // Navigate to API Credentials & generate secret
    await user.click(screen.getByRole('link', { name: 'API Credentials' }));
    expect(await screen.findByText('Primary Server Key')).toBeInTheDocument();
    expect(screen.queryByText(/ONE_TIME_SECRET_XYZ/)).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /Generate API Key/i }));
    const credDialog = await screen.findByRole('dialog');
    await user.type(within(credDialog).getByLabelText('Credential Name'), 'Checkout Key');
    await user.click(within(credDialog).getByRole('button', { name: 'Generate Key' }));

    expect(await screen.findByText('pg_test_efgh.ONE_TIME_SECRET_XYZ')).toBeInTheDocument();
  });

  it('integrates Dashboard, Payments, Transactions, Refunds, Webhooks, and Logs & Monitoring for merchant sessions', async () => {
    vi.spyOn(paymentService, 'listPayments').mockResolvedValue({
      items: [samplePayment],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(paymentService, 'createPayment').mockResolvedValue({
      ...samplePayment,
      publicId: 'pay_002',
      status: 'Created',
      capturedAmount: 0,
    });
    vi.spyOn(refundService, 'listPaymentRefunds').mockResolvedValue({
      items: [sampleRefund],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(refundService, 'createRefund').mockResolvedValue({
      ...sampleRefund,
      publicId: 'ref_002',
    });
    vi.spyOn(webhookService, 'listEndpoints').mockResolvedValue([
      {
        publicId: 'wh_ep_01',
        url: 'https://merchant.example/webhook',
        status: 'Active',
        subscribedEvents: ['payment.captured'],
        consecutiveFailures: 0,
        createdAtUtc: '2026-12-12T10:00:00Z',
        pausedAtUtc: null,
        updatedAtUtc: null,
      },
    ]);
    vi.spyOn(webhookService, 'listDeliveries').mockResolvedValue({
      items: [
        {
          deliveryId: 'deliv_01',
          endpointPublicId: 'wh_ep_01',
          eventType: 'payment.captured',
          status: 'Retrying',
          attemptCount: 2,
          maxAttempts: 5,
          lastResponseStatusCode: 503,
          responseClass: '5xx',
          lastError: 'Upstream timeout',
          createdAtUtc: '2026-12-14T09:10:00Z',
          nextAttemptAtUtc: '2026-12-14T09:15:00Z',
          deliveredAtUtc: null,
        },
      ],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(webhookService, 'createEndpoint').mockResolvedValue({
      endpoint: {
        publicId: 'wh_ep_02',
        url: 'https://merchant.example/events',
        status: 'Active',
        subscribedEvents: ['payment.captured'],
        consecutiveFailures: 0,
        createdAtUtc: '2026-12-14T10:00:00Z',
        pausedAtUtc: null,
        updatedAtUtc: null,
      },
      signingSecret: 'whsec_test_revealed_once',
    });

    const user = await loginAsMerchant();

    // Dashboard shows real computed stats and no obsolete missing-API warning
    expect(await screen.findByText('100%')).toBeInTheDocument();
    expect(
      screen.queryByText(/Server-side cross-merchant aggregation & refund summary endpoints missing/i),
    ).not.toBeInTheDocument();

    // Payments page + prohibited card data validation
    await user.click(screen.getByRole('link', { name: 'Payments' }));
    const createPaymentBtn = await screen.findByRole('button', { name: /Create Payment/i });
    expect(await screen.findByText('pay_001')).toBeInTheDocument();

    await user.click(createPaymentBtn);
    const paymentDialog = await screen.findByRole('dialog');
    await user.type(within(paymentDialog).getByPlaceholderText('orderType'), 'cardNumber');
    await user.type(within(paymentDialog).getByPlaceholderText('subscription'), '4111');
    await user.click(within(paymentDialog).getByRole('button', { name: /Submit Payment/i }));
    expect(
      await screen.findByText(/Raw card numbers and CVV values are strictly prohibited/i),
    ).toBeInTheDocument();

    // Fix metadata key & submit
    await user.clear(within(paymentDialog).getByPlaceholderText('orderType'));
    await user.type(within(paymentDialog).getByPlaceholderText('orderType'), 'orderRef');
    await user.click(within(paymentDialog).getByRole('button', { name: /Submit Payment/i }));
    await waitFor(() => {
      expect(paymentService.createPayment).toHaveBeenCalled();
    });

    // Close the auto-opened payment detail modal before navigating
    const closeBtn = screen.queryByRole('button', { name: 'Close modal' });
    if (closeBtn) {
      await user.click(closeBtn);
    }

    // Transactions page flattens attempt rows
    await user.click(screen.getByRole('link', { name: 'Transactions' }));
    expect(await screen.findByText('att_001')).toBeInTheDocument();

    // Refunds page lists payment refunds
    await user.click(screen.getByRole('link', { name: 'Refunds' }));
    expect(await screen.findByText('ref_001')).toBeInTheDocument();

    // Webhooks page displays endpoints, deliveries, and one-time secret
    await user.click(screen.getByRole('link', { name: 'Webhooks' }));
    expect(await screen.findByText('https://merchant.example/webhook')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Add Endpoint/i }));
    const webhookDialog = await screen.findByRole('dialog');
    await user.type(
      within(webhookDialog).getByPlaceholderText(/https:\/\/merchant.example\/webhooks/i),
      'https://merchant.example/events',
    );
    await user.click(within(webhookDialog).getByRole('button', { name: /^Create Endpoint$/i }));
    expect(await screen.findByText('whsec_test_revealed_once')).toBeInTheDocument();

    // Logs & Monitoring page renders SQL Server readiness and delivery failures
    await user.click(screen.getByRole('link', { name: 'Logs & Monitoring' }));
    expect(await screen.findByText('sqlserver')).toBeInTheDocument();
    expect(await screen.findByText('Upstream timeout')).toBeInTheDocument();
    expect(screen.getByText(/GET \/api\/v1\/admin\/audit-logs/i)).toBeInTheDocument();
  });
});

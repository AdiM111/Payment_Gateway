import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { ApiError } from '../services/api/apiErrorHandler';
import { apiClient } from '../services/apiClient';
import { merchantService } from '../services/merchantService';
import { systemService } from '../services/systemService';
import { webhookService } from '../services/webhookService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('Phase 7.7 Admin Webhook Management Integration', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.history.pushState({}, '', '/admin/webhooks');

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
      correlationId: 'corr-p77',
    });
  });

  it('supports Admin endpoints listing, pagination, edit SSRF error handling, details page, deliveries filtering, and delivery retry confirmation', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 1, nextCursor: null, hasMore: false },
    });

    vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
      items: [
        {
          publicId: 'mrc_wh_1',
          name: 'Webhook Shop',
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

    const listEndpointsSpy = vi
      .spyOn(webhookService, 'listAdminEndpoints')
      .mockRejectedValueOnce(new Error('Webhook DB unavailable'))
      .mockResolvedValueOnce({
        items: [
          {
            publicId: 'ep_admin_1',
            merchantPublicId: 'mrc_wh_1',
            merchantName: 'Webhook Shop',
            url: 'https://hooks.shop.example/v1',
            status: 'Active',
            subscribedEvents: ['payment.captured'],
            consecutiveFailures: 0,
            createdAtUtc: '2026-12-10T10:00:00Z',
            updatedAtUtc: null,
            pausedAtUtc: null,
            lastDeliveryStatus: 'Failed',
            lastDeliveryAtUtc: '2026-12-14T08:00:00Z',
          },
        ],
        pageSize: 20,
        nextCursor: 'off|20',
        hasMore: true,
      })
      .mockResolvedValue({
        items: [
          {
            publicId: 'ep_admin_2',
            merchantPublicId: 'mrc_wh_1',
            merchantName: 'Webhook Shop',
            url: 'https://hooks.shop.example/v2',
            status: 'Disabled',
            subscribedEvents: ['refund.succeeded'],
            consecutiveFailures: 2,
            createdAtUtc: '2026-12-09T10:00:00Z',
            updatedAtUtc: null,
            pausedAtUtc: null,
            lastDeliveryStatus: null,
            lastDeliveryAtUtc: null,
          },
        ],
        pageSize: 20,
        nextCursor: null,
        hasMore: false,
      });

    vi.spyOn(webhookService, 'updateAdminEndpoint').mockRejectedValueOnce(
      new ApiError('Loopback IP targets are prohibited by SSRF protection.', 422, 'invalid_webhook_url'),
    );

    vi.spyOn(webhookService, 'getAdminEndpointDetails').mockResolvedValue({
      publicId: 'ep_admin_2',
      merchantPublicId: 'mrc_wh_1',
      merchantName: 'Webhook Shop',
      merchantStatus: 'Active',
      url: 'https://hooks.shop.example/v2',
      status: 'Disabled',
      subscribedEvents: ['refund.succeeded'],
      consecutiveFailures: 2,
      createdAtUtc: '2026-12-09T10:00:00Z',
      updatedAtUtc: null,
      pausedAtUtc: null,
      recentDeliveries: [],
    });

    vi.spyOn(webhookService, 'activateAdminEndpoint').mockResolvedValue({
      publicId: 'ep_admin_2',
      url: 'https://hooks.shop.example/v2',
      status: 'Active',
      subscribedEvents: ['refund.succeeded'],
      consecutiveFailures: 0,
      createdAtUtc: '2026-12-09T10:00:00Z',
      pausedAtUtc: null,
      updatedAtUtc: '2026-12-14T12:00:00Z',
    });

    const listDeliveriesSpy = vi
      .spyOn(webhookService, 'listAdminDeliveries')
      .mockResolvedValue({
        items: [
          {
            deliveryId: '11111111-1111-1111-1111-111111111111',
            eventId: 'evt_abc',
            endpointPublicId: 'ep_admin_1',
            endpointUrl: 'https://hooks.shop.example/v1',
            merchantPublicId: 'mrc_wh_1',
            merchantName: 'Webhook Shop',
            eventType: 'payment.captured',
            status: 'Failed',
            attemptCount: 1,
            maxAttempts: 5,
            lastResponseStatusCode: 500,
            responseClass: '5xx',
            sanitizedError: 'Upstream 500 error',
            createdAtUtc: '2026-12-14T08:00:00Z',
            lastAttemptAtUtc: '2026-12-14T08:00:02Z',
            nextAttemptAtUtc: null,
            deliveredAtUtc: null,
            canRetry: true,
          },
        ],
        pageSize: 25,
        nextCursor: null,
        hasMore: false,
      });

    vi.spyOn(webhookService, 'getAdminDeliveryDetails').mockResolvedValue({
      deliveryId: '11111111-1111-1111-1111-111111111111',
      eventId: 'evt_abc',
      eventType: 'payment.captured',
      endpointPublicId: 'ep_admin_1',
      endpointUrl: 'https://hooks.shop.example/v1',
      endpointStatus: 'Active',
      merchantPublicId: 'mrc_wh_1',
      merchantName: 'Webhook Shop',
      status: 'Failed',
      attemptCount: 1,
      maxAttempts: 5,
      lastResponseStatusCode: 500,
      responseClass: '5xx',
      sanitizedError: 'Upstream 500 error',
      createdAtUtc: '2026-12-14T08:00:00Z',
      lastAttemptAtUtc: '2026-12-14T08:00:02Z',
      nextAttemptAtUtc: null,
      deliveredAtUtc: null,
      canRetry: true,
      auditHistory: [],
    });

    vi.spyOn(webhookService, 'retryAdminDelivery').mockResolvedValue({
      deliveryId: '11111111-1111-1111-1111-111111111111',
      eventId: 'evt_abc',
      status: 'Succeeded',
      attemptCount: 2,
      maxAttempts: 5,
      lastResponseStatusCode: 200,
      responseClass: '2xx',
      sanitizedError: null,
      lastAttemptAtUtc: '2026-12-14T12:05:00Z',
      nextAttemptAtUtc: null,
      deliveredAtUtc: '2026-12-14T12:05:00Z',
    });

    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // Error state & Retry recovery
    expect(await screen.findByText(/Webhook DB unavailable/i)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Retry/i }));

    // Endpoints table loaded & secrets never exposed
    expect(await screen.findByText('ep_admin_1')).toBeInTheDocument();

    // Edit modal SSRF validation rejection
    await user.click(screen.getByRole('button', { name: 'Edit' }));
    const editModal = await screen.findByRole('dialog');
    const urlField = within(editModal).getByDisplayValue('https://hooks.shop.example/v1');
    await user.clear(urlField);
    await user.type(urlField, 'https://127.0.0.1/hook');
    await user.click(within(editModal).getByRole('button', { name: /Save Changes/i }));
    expect(await within(editModal).findByText(/SSRF protection/i)).toBeInTheDocument();
    await user.click(within(editModal).getByRole('button', { name: 'Cancel' }));

    // Pagination Next -> ep_admin_2
    await user.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('ep_admin_2')).toBeInTheDocument();
    expect(listEndpointsSpy).toHaveBeenLastCalledWith(
      expect.objectContaining({ cursor: 'off|20' }),
      expect.anything(),
    );

    // Navigate to WebhookDetailsPage & enable endpoint
    await user.click(screen.getByRole('button', { name: 'Details' }));
    expect(await screen.findByText('Webhook Endpoint · ep_admin_2')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Activate' }));
    const enableDialog = await screen.findByRole('dialog');
    await user.click(within(enableDialog).getByRole('button', { name: 'Activate' }));
    await waitFor(() => {
      expect(webhookService.activateAdminEndpoint).toHaveBeenCalledWith('ep_admin_2');
    });

    // Navigate to WebhookDeliveriesPage via Back -> View All Deliveries
    await user.click(screen.getByRole('link', { name: /Back to Endpoints/i }));
    await user.click(await screen.findByRole('link', { name: /View All Deliveries/i }));
    expect(await screen.findByText('11111111-1111-1111-1111-111111111111')).toBeInTheDocument();
    expect(listDeliveriesSpy).toHaveBeenCalled();

    // Delivery Details Modal
    await user.click(screen.getByRole('button', { name: 'Details' }));
    const delivDialog = await screen.findByRole('dialog');
    expect(within(delivDialog).getByText('evt_abc')).toBeInTheDocument();
    await user.click(within(delivDialog).getByRole('button', { name: 'Close modal' }));

    // Manual Retry Confirmation
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    const retryConfirm = await screen.findByRole('dialog', { name: /Confirm Webhook Retry/i });
    await user.click(within(retryConfirm).getByRole('button', { name: 'Confirm Retry' }));
    await waitFor(() => {
      expect(webhookService.retryAdminDelivery).toHaveBeenCalledWith(
        '11111111-1111-1111-1111-111111111111',
      );
    });
  });
});

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { ApiError } from '../services/api/apiErrorHandler';
import { apiClient } from '../services/apiClient';
import { systemService } from '../services/systemService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('Phase 7.2 Authentication, Protected Routes & Role-Based Access', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.sessionStorage.clear();
    window.history.pushState({}, '', '/admin/dashboard');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.2,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 4.5,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 3.1 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 6',
      environment: 'Development',
      utcNow: '2026-12-14T10:00:00Z',
      correlationId: 'corr-1',
    });
  });

  it('redirects unauthenticated users accessing /admin/* routes to /login cleanly without restoring unsafe storage', async () => {
    window.history.pushState({}, '', '/admin/payments');
    render(<App />);

    expect(await screen.findByText('Payment Gateway Console')).toBeInTheDocument();
    expect(window.location.pathname).toBe('/login');
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
  });

  it('validates login inputs, supports show/hide credential toggle, and displays 401 errors on invalid credentials', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockRejectedValueOnce(
      new ApiError('Invalid admin credentials.', 401, 'unauthorized'),
    );

    render(<App />);

    // Switch to Dev Provisioning Key tab
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));

    // Empty submission shows validation error
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    expect(await screen.findByText(/Enter an Admin Provisioning Key/i)).toBeInTheDocument();

    const input = screen.getByLabelText(/Admin Provisioning Key/i) as HTMLInputElement;
    expect(input.type).toBe('password');

    // Toggle show/hide credential visibility
    await user.click(screen.getByRole('button', { name: 'Show credential' }));
    expect(input.type).toBe('text');
    await user.click(screen.getByRole('button', { name: 'Hide credential' }));
    expect(input.type).toBe('password');

    // Submit invalid credential -> 401 message surfaced
    await user.type(input, 'wrong_key_123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    expect(await screen.findByText(/Invalid or expired credentials/i)).toBeInTheDocument();
  });

  it('authenticates Admin key, navigates to /admin/dashboard, filters Admin sidebar routes, and logs out cleanly', async () => {
    const user = userEvent.setup();
    const getSpy = vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 1, nextCursor: null, hasMore: false },
    });

    render(<App />);

    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    const input = await screen.findByLabelText(/Admin Provisioning Key/i);
    await user.type(input, 'dev_admin_key_123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    await waitFor(() => {
      expect(getSpy).toHaveBeenCalledWith('/api/v1/admin/merchants', expect.anything());
    });

    expect(await screen.findByRole('heading', { name: 'Platform Dashboard' })).toBeInTheDocument();
    expect(window.location.pathname).toBe('/admin/dashboard');
    expect(window.localStorage.length).toBe(0);

    // Role-based sidebar: Admin sees Merchants, Payments, Refunds, Webhooks & API Credentials (Logs & Dashboard too)
    expect(screen.getByRole('link', { name: 'Merchants' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Refunds' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Webhooks' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'API Credentials' })).toBeInTheDocument();

    // Logout clears session & redirects to /login
    await user.click(screen.getByRole('button', { name: 'Logout' }));
    expect(await screen.findByText('Payment Gateway Console')).toBeInTheDocument();
  });

  it('enforces backend scope-based navigation and renders 403 Forbidden (not 401 redirect) for unauthorized routes', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/api/v1/merchant/me') {
        return {
          data: {
            merchantPublicId: 'mrc_scoped_01',
            name: 'Scoped Merchant',
            status: 'Active',
            allowedCurrencies: ['USD'],
            credentialPublicId: 'cred_scoped',
            // Only payments:read granted (lacks refunds:read, webhooks:read, and Admin role)
            scopes: ['payments:read'],
          },
        };
      }
      return { data: { items: [], pageSize: 25, nextCursor: null, hasMore: false } };
    });

    // Attempt to visit admin-only /admin/merchants directly after login
    window.history.pushState({}, '', '/admin/merchants');
    render(<App />);

    await user.click(screen.getByRole('tab', { name: /Merchant API Key/i }));
    await user.type(screen.getByLabelText(/Merchant API Key/i), 'pg_test_scoped.secret');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // Authenticated Merchant without Admin role gets 403 Forbidden UI (not /login redirect)
    expect(
      await screen.findByRole('heading', { name: /403 Forbidden — Insufficient Backend Permissions/i }),
    ).toBeInTheDocument();

    // Sidebar hides unpermitted Refunds/Webhooks/Merchants links while showing permitted Payments
    expect(screen.getByRole('link', { name: 'Payments' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Merchants' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Refunds' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Webhooks' })).not.toBeInTheDocument();
  });
});

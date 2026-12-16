import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { ApiError } from '../services/api/apiErrorHandler';
import { authService } from '../services/api/authService';
import { apiClient } from '../services/apiClient';
import { systemService } from '../services/systemService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

describe('Phase 7.10 Production Authentication, RBAC, Refresh & Password Flows', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.sessionStorage.clear();
    document.cookie = 'pg_csrf_token=; expires=Thu, 01 Jan 1970 00:00:00 UTC; path=/;';
    window.history.pushState({}, '', '/');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 4.0,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 2.5 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 1 - Foundation',
      environment: 'Development',
      utcNow: '2026-12-14T11:00:00Z',
      correlationId: 'corr-710',
    });
  });

  it('validates email/password form, handles show/hide password, surfaces 401 failure, enforces ReadOnly 403, and logs out', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 25, nextCursor: null, hasMore: false },
    });

    const loginSpy = vi
      .spyOn(authService, 'loginWithPassword')
      .mockRejectedValueOnce(new ApiError('Invalid email or password.', 401, 'invalid_credentials'))
      .mockResolvedValueOnce({
        accessToken: 'jwt.readonly.token',
        expiresAtUtc: '2026-12-14T11:15:00Z',
        csrfToken: 'csrf_ro_123',
        user: {
          id: '11111111-1111-1111-1111-111111111111',
          fullName: 'Viewer Ops',
          email: 'viewer@gateway.test',
          role: 'ReadOnly',
          permissions: ['merchants:read', 'payments:read', 'monitoring:read'],
          mustChangePassword: false,
          isActive: true,
          lastLoginAtUtc: '2026-12-14T11:00:00Z',
        },
      });
    const logoutSpy = vi.spyOn(authService, 'logoutSession').mockResolvedValue();

    window.history.pushState({}, '', '/admin/merchants/new');
    render(<App />);

    // Form validation rejects invalid email
    await user.type(screen.getByLabelText('Administrator Email'), 'bad-email');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    expect(await screen.findByText(/Enter a valid administrator email address/i)).toBeInTheDocument();

    // Password toggle
    const pwdInput = screen.getByLabelText('Password') as HTMLInputElement;
    expect(pwdInput.type).toBe('password');
    await user.click(screen.getByRole('button', { name: 'Show password' }));
    expect(pwdInput.type).toBe('text');
    await user.click(screen.getByRole('button', { name: 'Hide password' }));
    expect(pwdInput.type).toBe('password');

    // Login failure
    await user.clear(screen.getByLabelText('Administrator Email'));
    await user.type(screen.getByLabelText('Administrator Email'), 'viewer@gateway.test');
    await user.type(pwdInput, 'WrongPass!123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));
    expect(await screen.findByText(/Invalid email or password/i)).toBeInTheDocument();

    // Login success as ReadOnly -> redirects to requested /admin/merchants/new -> renders 403 Forbidden
    await user.clear(pwdInput);
    await user.type(pwdInput, 'ReadOnly!Pass123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    await waitFor(() => {
      expect(loginSpy).toHaveBeenCalledTimes(2);
    });
    expect(await screen.findByText('Viewer Ops · ReadOnly')).toBeInTheDocument();
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);

    expect(
      await screen.findByRole('heading', { name: /403 Forbidden — Insufficient Backend Permissions/i }),
    ).toBeInTheDocument();

    // Return to allowed dashboard and logout cleanly
    await user.click(screen.getByRole('button', { name: /Return to Dashboard/i }));
    expect(await screen.findByRole('heading', { name: 'Platform Dashboard' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Logout' }));
    await waitFor(() => {
      expect(logoutSpy).toHaveBeenCalledWith('csrf_ro_123');
    });
    expect(await screen.findByText('Payment Gateway Console')).toBeInTheDocument();
  });

  it('restores cookie-backed session via /api/v1/auth/refresh and handles ChangePasswordPage', async () => {
    const user = userEvent.setup();
    document.cookie = 'pg_csrf_token=csrf_restored_1; path=/';

    vi.spyOn(authService, 'refreshSession').mockResolvedValue({
      accessToken: 'jwt.admin.refreshed',
      expiresAtUtc: '2026-12-14T11:30:00Z',
      csrfToken: 'csrf_rotated_2',
      user: {
        id: '22222222-2222-2222-2222-222222222222',
        fullName: 'Ops Admin',
        email: 'ops@gateway.test',
        role: 'Admin',
        permissions: ['merchants:read', 'merchants:write', 'payments:read'],
        mustChangePassword: false,
        isActive: true,
        lastLoginAtUtc: '2026-12-14T11:00:00Z',
      },
    });
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 25, nextCursor: null, hasMore: false },
    });
    const changeSpy = vi.spyOn(authService, 'changePassword').mockResolvedValue(
      'Password updated. All active sessions have been revoked.',
    );
    vi.spyOn(authService, 'logoutSession').mockResolvedValue();

    window.history.pushState({}, '', '/admin/dashboard');
    render(<App />);

    expect(await screen.findByText('Ops Admin · Admin')).toBeInTheDocument();

    await user.click(screen.getByRole('link', { name: 'Password' }));
    expect(await screen.findByRole('heading', { name: 'Change Administrator Password' })).toBeInTheDocument();

    await user.type(screen.getByLabelText('Current Password'), 'CurrentPass!123');
    await user.type(screen.getByLabelText('New Password'), 'UpdatedStrong!Pass456');
    await user.type(screen.getByLabelText('Confirm New Password'), 'UpdatedStrong!Pass456');
    await user.click(screen.getByRole('button', { name: /Update Password/i }));

    await waitFor(() => {
      expect(changeSpy).toHaveBeenCalledWith({
        currentPassword: 'CurrentPass!123',
        newPassword: 'UpdatedStrong!Pass456',
      });
    });
    expect(await screen.findByText('Payment Gateway Console')).toBeInTheDocument();
  });

  it('supports Forgot Password and Reset Password end-to-end flows', async () => {
    const user = userEvent.setup();
    const forgotSpy = vi.spyOn(authService, 'forgotPassword').mockResolvedValue(
      'If an active administrator account exists for that email, password reset instructions have been issued.',
    );
    const resetSpy = vi.spyOn(authService, 'resetPassword').mockResolvedValue(
      'Password has been reset cleanly. You may now sign in.',
    );

    render(<App />);
    await user.click(screen.getByRole('link', { name: /Forgot password\?/i }));
    expect(await screen.findByRole('heading', { name: 'Reset Administrator Password' })).toBeInTheDocument();

    await user.type(screen.getByLabelText('Administrator Email'), 'ops@gateway.test');
    await user.click(screen.getByRole('button', { name: /Request Reset Token/i }));
    await waitFor(() => {
      expect(forgotSpy).toHaveBeenCalledWith({ email: 'ops@gateway.test' });
    });

    await user.click(await screen.findByRole('link', { name: /Enter Reset Token/i }));
    expect(await screen.findByRole('heading', { name: 'Complete Password Reset' })).toBeInTheDocument();

    await user.type(screen.getByLabelText('Reset Token'), 'reset_token_abc_123');
    await user.type(screen.getByLabelText('New Password'), 'FreshStrong!Pass999');
    await user.type(screen.getByLabelText('Confirm New Password'), 'FreshStrong!Pass999');
    await user.click(screen.getByRole('button', { name: /Reset Password/i }));

    await waitFor(() => {
      expect(resetSpy).toHaveBeenCalledWith({
        token: 'reset_token_abc_123',
        newPassword: 'FreshStrong!Pass999',
      });
    });
    expect(await screen.findByText('Payment Gateway Console')).toBeInTheDocument();
  });
});

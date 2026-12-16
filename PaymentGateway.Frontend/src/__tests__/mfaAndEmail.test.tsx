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

vi.mock('qrcode', () => ({
  default: {
    toDataURL: vi.fn().mockResolvedValue('data:image/png;base64,MOCK_QR_DATA'),
  },
}));

const baseSuperAdmin = {
  id: '22222222-2222-2222-2222-222222222222',
  fullName: 'Root SuperAdmin',
  email: 'superadmin@gateway.test',
  role: 'SuperAdmin',
  permissions: ['merchants:read', 'merchants:write', 'payments:read', 'monitoring:read'],
  mustChangePassword: false,
  isActive: true,
  lastLoginAtUtc: '2026-12-15T10:00:00Z',
  mfaEnabled: true,
  mfaRequired: true,
};

describe('Phase 7.14 Transactional Email & Admin MFA UI', () => {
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
      totalDurationMs: 2.0,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 1.0 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 7.14',
      environment: 'Development',
      utcNow: '2026-12-15T10:00:00Z',
      correlationId: 'corr-714',
    });
  });

  it('handles MFA challenge step during login with TOTP error recovery and recovery code verification', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [], pageSize: 25, nextCursor: null, hasMore: false },
    });

    vi.spyOn(authService, 'loginWithPassword').mockResolvedValue({
      accessToken: null,
      expiresAtUtc: null,
      csrfToken: null,
      user: baseSuperAdmin,
      requiresMfa: true,
      mfaChallengeToken: 'mfa_chal_abc',
      challengeExpiresAtUtc: '2026-12-15T10:05:00Z',
    });

    const verifySpy = vi
      .spyOn(authService, 'verifyMfaChallenge')
      .mockRejectedValueOnce(new ApiError('Invalid or already used authenticator code.', 401, 'invalid_mfa_code'))
      .mockResolvedValueOnce({
        accessToken: 'jwt.verified.mfa',
        expiresAtUtc: '2026-12-15T10:15:00Z',
        csrfToken: 'csrf_mfa_ok',
        user: baseSuperAdmin,
      });

    window.history.pushState({}, '', '/login');
    render(<App />);

    await user.type(screen.getByLabelText('Administrator Email'), 'superadmin@gateway.test');
    await user.type(screen.getByLabelText('Password'), 'RootSuper!Pass123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    expect(await screen.findByText(/Two-Factor Verification Required/i)).toBeInTheDocument();

    // Invalid TOTP surfaces error cleanly
    const codeInput = screen.getByLabelText(/Authenticator Code/i);
    await user.type(codeInput, '111222');
    await user.click(screen.getByRole('button', { name: /Verify & Complete Sign In/i }));
    expect(await screen.findByText(/Invalid or already used authenticator code/i)).toBeInTheDocument();

    // Switch to recovery code mode and complete sign-in
    await user.click(screen.getByRole('button', { name: /Use a Recovery Code/i }));
    const recInput = screen.getByLabelText(/Recovery Code/i);
    await user.type(recInput, 'ABCD-EFGH-JKLM');
    await user.click(screen.getByRole('button', { name: /Verify & Complete Sign In/i }));

    await waitFor(() => {
      expect(verifySpy).toHaveBeenLastCalledWith({
        challengeToken: 'mfa_chal_abc',
        code: 'ABCD-EFGH-JKLM',
        isRecoveryCode: true,
      });
    });

    expect(await screen.findByText(/Root SuperAdmin · SuperAdmin/i)).toBeInTheDocument();
  }, 15_000);

  it('redirects mandatory MFA enrollment session to /admin/mfa, renders local QR, confirms TOTP, and shows one-time recovery codes', async () => {
    const user = userEvent.setup();
    vi.spyOn(authService, 'loginWithPassword').mockResolvedValue({
      accessToken: 'jwt.setup.restricted',
      expiresAtUtc: '2026-12-15T10:15:00Z',
      csrfToken: null,
      user: { ...baseSuperAdmin, mfaEnabled: false, mfaRequired: true },
      requiresMfa: false,
      mfaEnrollmentRequired: true,
    });

    vi.spyOn(authService, 'getMfaStatus')
      .mockResolvedValueOnce({
        mfaEnabled: false,
        mfaRequiredForRole: true,
        hasPendingEnrollment: false,
        pendingEnrollmentExpiresAtUtc: null,
        remainingRecoveryCodesCount: 0,
        mfaEnabledAtUtc: null,
      })
      .mockResolvedValue({
        mfaEnabled: true,
        mfaRequiredForRole: true,
        hasPendingEnrollment: false,
        pendingEnrollmentExpiresAtUtc: null,
        remainingRecoveryCodesCount: 10,
        mfaEnabledAtUtc: '2026-12-15T10:02:00Z',
      });

    vi.spyOn(authService, 'beginMfaEnrollment').mockResolvedValue({
      manualEntryKey: 'JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP',
      provisioningUri: 'otpauth://totp/PaymentGateway:superadmin@gateway.test?secret=JBSWY3DPEHPK3PXP',
      issuer: 'PaymentGateway',
      accountEmail: 'superadmin@gateway.test',
      expiresAtUtc: '2026-12-15T10:12:00Z',
    });

    vi.spyOn(authService, 'confirmMfaEnrollment').mockResolvedValue({
      mfaEnabled: true,
      recoveryCodes: ['AAAA-BBBB-CCCC', 'DDDD-EEEE-FFFF'],
    });

    window.history.pushState({}, '', '/admin/dashboard');
    render(<App />);

    await user.type(await screen.findByLabelText('Administrator Email'), 'superadmin@gateway.test');
    await user.type(screen.getByLabelText('Password'), 'RootSuper!Pass123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // ProtectedRoute blocks /admin/dashboard and routes cleanly to /admin/mfa
    expect(await screen.findByText(/MFA Enrollment Mandatory for Administrative Access/i)).toBeInTheDocument();

    const enableBtn = await screen.findByRole('button', { name: /Enable Two-Factor Authentication/i });
    await user.click(enableBtn);
    const qrImg = await screen.findByAltText('MFA TOTP QR Code');
    expect(qrImg).toHaveAttribute('src', 'data:image/png;base64,MOCK_QR_DATA');

    // Secret hidden by default, toggle reveals manual key
    expect(screen.queryByTestId('manual-totp-secret')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Show Manual Key/i }));
    expect(screen.getByTestId('manual-totp-secret')).toHaveTextContent('JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP');

    await user.type(screen.getByLabelText(/Verification Code/i), '123456');
    await user.click(screen.getByRole('button', { name: /Verify & Enable MFA/i }));

    const codesContainer = await screen.findByTestId('recovery-codes-list');
    expect(codesContainer).toHaveTextContent('AAAA-BBBB-CCCC');
    expect(codesContainer).toHaveTextContent('DDDD-EEEE-FFFF');

    // Never persisted to browser storage
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
  }, 15_000);

  it('strips password reset token query parameter from browser URL cleanly after mounting ResetPasswordPage', async () => {
    const user = userEvent.setup();
    const resetSpy = vi.spyOn(authService, 'resetPassword').mockResolvedValue('Password has been reset cleanly.');

    window.history.pushState({}, '', '/reset-password?token=raw_email_reset_token_999');
    render(<App />);

    const tokenInput = (await screen.findByLabelText('Reset Token')) as HTMLInputElement;
    expect(tokenInput.value).toBe('raw_email_reset_token_999');
    expect(window.location.search).toBe('');

    await user.type(screen.getByLabelText('New Password'), 'VeryStrong!Pass987');
    await user.type(screen.getByLabelText('Confirm New Password'), 'VeryStrong!Pass987');
    await user.click(screen.getByRole('button', { name: /Reset Password/i }));

    await waitFor(() => {
      expect(resetSpy).toHaveBeenCalledWith({
        token: 'raw_email_reset_token_999',
        newPassword: 'VeryStrong!Pass987',
      });
    });
  });

  it('supports recovery code regeneration, self-service MFA disable, and SuperAdmin target MFA reset', async () => {
    const user = userEvent.setup();
    vi.spyOn(authService, 'loginWithPassword').mockResolvedValue({
      accessToken: 'jwt.super.full',
      expiresAtUtc: '2026-12-15T10:15:00Z',
      csrfToken: 'csrf_full_1',
      user: baseSuperAdmin,
    });
    vi.spyOn(authService, 'getMfaStatus').mockResolvedValue({
      mfaEnabled: true,
      mfaRequiredForRole: true,
      hasPendingEnrollment: false,
      pendingEnrollmentExpiresAtUtc: null,
      remainingRecoveryCodesCount: 10,
      mfaEnabledAtUtc: '2026-12-15T09:00:00Z',
    });
    vi.spyOn(authService, 'listAdminUsers').mockResolvedValue([
      {
        ...baseSuperAdmin,
        createdAtUtc: '2026-12-15T07:00:00Z',
        updatedAtUtc: null,
      },
      {
        id: '33333333-3333-3333-3333-333333333333',
        fullName: 'Ops Admin',
        email: 'ops@gateway.test',
        role: 'Admin',
        isActive: true,
        mustChangePassword: false,
        createdAtUtc: '2026-12-15T08:00:00Z',
        updatedAtUtc: null,
        lastLoginAtUtc: null,
        mfaEnabled: true,
      },
    ]);
    const regenSpy = vi.spyOn(authService, 'regenerateRecoveryCodes').mockResolvedValue({
      mfaEnabled: true,
      recoveryCodes: ['ZZZZ-YYYY-XXXX', 'WWWW-VVVV-UUUU'],
    });
    const disableSpy = vi.spyOn(authService, 'disableMfa').mockResolvedValue('Two-factor authentication has been disabled.');
    const resetTargetSpy = vi.spyOn(authService, 'resetAdminUserMfa').mockResolvedValue('Target MFA reset.');

    window.history.pushState({}, '', '/admin/mfa');
    render(<App />);

    await user.type(await screen.findByLabelText('Administrator Email'), 'superadmin@gateway.test');
    await user.type(screen.getByLabelText('Password'), 'RootSuper!Pass123');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // Regenerate recovery codes
    await user.type(await screen.findByLabelText('Current Password'), 'RootSuper!Pass123');
    await user.type(screen.getByLabelText(/Authenticator Code/i), '654321');
    await user.click(screen.getByRole('button', { name: /Regenerate Recovery Codes/i }));

    await waitFor(() => {
      expect(regenSpy).toHaveBeenCalledWith({
        currentPassword: 'RootSuper!Pass123',
        code: '654321',
        isRecoveryCode: false,
      });
    });
    expect(await screen.findByTestId('recovery-codes-list')).toHaveTextContent('ZZZZ-YYYY-XXXX');

    // Disable MFA action
    await user.type(screen.getByLabelText('Current Password'), 'RootSuper!Pass123');
    await user.type(screen.getByLabelText(/Authenticator Code/i), '112233');
    await user.click(screen.getByRole('button', { name: /Disable MFA/i }));

    await waitFor(() => {
      expect(disableSpy).toHaveBeenCalledWith({
        currentPassword: 'RootSuper!Pass123',
        code: '112233',
        isRecoveryCode: false,
      });
    });

    // SuperAdmin target user MFA recovery reset
    await user.selectOptions(screen.getByLabelText('Target Administrator'), '33333333-3333-3333-3333-333333333333');
    await user.type(screen.getByLabelText('Your SuperAdmin Password'), 'RootSuper!Pass123');
    await user.type(screen.getByLabelText(/Your TOTP Code/i), '998877');
    await user.type(screen.getByLabelText('Recovery Reset Reason'), 'Lost authenticator device');
    await user.click(screen.getByRole('button', { name: /Reset Target Administrator MFA/i }));

    await waitFor(() => {
      expect(resetTargetSpy).toHaveBeenCalledWith('33333333-3333-3333-3333-333333333333', {
        currentPassword: 'RootSuper!Pass123',
        totpCode: '998877',
        reason: 'Lost authenticator device',
      });
    });
  }, 20_000);
});

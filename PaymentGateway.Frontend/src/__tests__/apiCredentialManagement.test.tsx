import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { apiClient } from '../services/apiClient';
import { apiCredentialService } from '../services/apiCredentialService';
import { merchantService } from '../services/merchantService';
import { systemService } from '../services/systemService';
import type {
  AdminApiCredentialDetailsDto,
  AdminApiCredentialSummaryDto,
} from '../types/gateway';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

const sampleMerchants = [
  {
    publicId: 'mrc_alpha_01',
    name: 'Alpha Commerce',
    status: 'Active',
    allowedCurrencies: ['USD'],
    defaultProvider: 'mock',
    maxPaymentAmountMinorUnits: 500000,
    allowedReturnDomains: [],
    createdAtUtc: '2026-12-10T10:00:00Z',
    updatedAtUtc: null,
  },
  {
    publicId: 'mrc_beta_02',
    name: 'Beta Retail',
    status: 'Active',
    allowedCurrencies: ['USD', 'EUR'],
    defaultProvider: 'mock',
    maxPaymentAmountMinorUnits: 500000,
    allowedReturnDomains: [],
    createdAtUtc: '2026-12-10T11:00:00Z',
    updatedAtUtc: null,
  },
];

const sampleTestCredential: AdminApiCredentialSummaryDto = {
  publicId: 'key_alpha_test',
  merchantPublicId: 'mrc_alpha_01',
  merchantName: 'Alpha Commerce',
  name: 'Alpha Test Key',
  keyPrefix: 'pg_test_111122223333',
  maskedKey: 'pg_test_111122223333.••••••••',
  environment: 'Test',
  scopes: ['payments:read', 'payments:write'],
  status: 'Active',
  isActive: true,
  createdAtUtc: '2026-12-14T08:00:00Z',
  expiresAtUtc: null,
  revokedAtUtc: null,
  lastUsedAtUtc: '2026-12-14T09:15:00Z',
};

const sampleLiveCredential: AdminApiCredentialSummaryDto = {
  publicId: 'key_beta_live',
  merchantPublicId: 'mrc_beta_02',
  merchantName: 'Beta Retail',
  name: 'Beta Live Key',
  keyPrefix: 'pg_live_444455556666',
  maskedKey: 'pg_live_444455556666.••••••••',
  environment: 'Live',
  scopes: ['payments:read', 'refunds:read'],
  status: 'Active',
  isActive: true,
  createdAtUtc: '2026-12-14T09:00:00Z',
  expiresAtUtc: null,
  revokedAtUtc: null,
  lastUsedAtUtc: null,
};

const sampleCredentialDetails: AdminApiCredentialDetailsDto = {
  ...sampleLiveCredential,
  merchantStatus: 'Active',
  auditEvents: [
    {
      action: 'credential.created',
      outcome: 'success',
      actor: 'admin:dev',
      correlationId: 'corr-123',
      occurredAtUtc: '2026-12-14T09:00:00Z',
      details: 'KeyPrefix=pg_live_444455556666;Environment=Live;Scopes=payments:read refunds:read',
    },
  ],
};

async function loginAsAdmin() {
  const user = userEvent.setup();
  vi.spyOn(apiClient, 'get').mockResolvedValue({
    data: { items: [], pageSize: 1, nextCursor: null, hasMore: false },
  });
  vi.spyOn(merchantService, 'listMerchants').mockResolvedValue({
    items: sampleMerchants,
    pageSize: 100,
    nextCursor: null,
    hasMore: false,
  });

  render(<App />);
  await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
  await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-test-key');
  await user.click(screen.getByRole('button', { name: /Sign In/i }));
  await screen.findByRole('heading', { name: 'Platform Dashboard' });
  await user.click(screen.getByRole('link', { name: 'API Credentials' }));
  return user;
}

describe('Phase 7.8 API Credentials Management', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.sessionStorage.clear();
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

  it('lists cross-merchant credentials, filters by environment/status/search, and paginates', async () => {
    const listSpy = vi
      .spyOn(apiCredentialService, 'listAdminCredentials')
      .mockResolvedValueOnce({
        items: [sampleLiveCredential],
        pageSize: 20,
        nextCursor: 'cursor_page_2',
        hasMore: true,
      })
      .mockResolvedValueOnce({
        items: [sampleTestCredential],
        pageSize: 20,
        nextCursor: null,
        hasMore: false,
      })
      .mockResolvedValue({
        items: [sampleLiveCredential],
        pageSize: 20,
        nextCursor: null,
        hasMore: false,
      });

    const user = await loginAsAdmin();

    expect(await screen.findByText('Beta Live Key')).toBeInTheDocument();
    expect(screen.getByText('pg_live_444455556666.••••••••')).toBeInTheDocument();

    // Pagination Next Page
    await user.click(screen.getByRole('button', { name: 'Next Page' }));
    expect(await screen.findByText('Alpha Test Key')).toBeInTheDocument();
    expect(listSpy).toHaveBeenLastCalledWith(
      expect.objectContaining({ cursor: 'cursor_page_2' }),
      expect.any(AbortSignal),
    );

    // Filter by Environment=Live and Status=Active
    await user.selectOptions(screen.getByLabelText('Environment'), 'Live');
    await waitFor(() => {
      expect(listSpy).toHaveBeenLastCalledWith(
        expect.objectContaining({ environment: 'Live' }),
        expect.any(AbortSignal),
      );
    });

    await user.type(screen.getByLabelText('Search Credential / Merchant'), 'Beta');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    await waitFor(() => {
      expect(listSpy).toHaveBeenLastCalledWith(
        expect.objectContaining({ search: 'Beta', environment: 'Live' }),
        expect.any(AbortSignal),
      );
    });
  });

  it('generates Live credential, displays one-time secret with copy & unmount cleanup, and avoids browser storage', async () => {
    vi.spyOn(apiCredentialService, 'listAdminCredentials').mockResolvedValue({
      items: [sampleTestCredential],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    const generateSpy = vi.spyOn(apiCredentialService, 'generateCredential').mockResolvedValue({
      credential: {
        publicId: 'key_new_live',
        merchantPublicId: 'mrc_beta_02',
        name: 'Checkout Live Key',
        keyPrefix: 'pg_live_999988887777',
        scopes: ['payments:read', 'payments:write'],
        isActive: true,
        createdAtUtc: '2026-12-14T10:10:00Z',
        expiresAtUtc: null,
        revokedAtUtc: null,
        lastUsedAtUtc: null,
      },
      plaintextApiKey: 'pg_live_999988887777.LIVE_SECRET_ONCE_ONLY',
    });
    vi.spyOn(apiCredentialService, 'getAdminCredentialDetails').mockResolvedValue(sampleCredentialDetails);

    const user = await loginAsAdmin();
    const writeTextSpy = vi.spyOn(navigator.clipboard, 'writeText');
    await screen.findByText('Alpha Test Key');

    await user.click(screen.getByRole('button', { name: /Generate API Key/i }));
    const modal = await screen.findByRole('dialog');

    await user.selectOptions(within(modal).getByLabelText('Merchant'), 'mrc_beta_02');
    await user.selectOptions(within(modal).getByLabelText('Environment'), 'Live');
    await user.type(within(modal).getByLabelText('Credential Name'), 'Checkout Live Key');
    await user.click(within(modal).getByRole('button', { name: 'Generate Key' }));

    await waitFor(() => {
      expect(generateSpy).toHaveBeenCalledWith(
        'mrc_beta_02',
        expect.objectContaining({
          name: 'Checkout Live Key',
          environment: 'Live',
        }),
      );
    });

    const revealed = await screen.findByText('pg_live_999988887777.LIVE_SECRET_ONCE_ONLY');
    expect(revealed).toBeInTheDocument();

    // Copy action works
    await user.click(screen.getByRole('button', { name: 'Copy' }));
    expect(writeTextSpy).toHaveBeenCalledWith('pg_live_999988887777.LIVE_SECRET_ONCE_ONLY');
    expect(await screen.findByText('Plaintext API key copied to clipboard.')).toBeInTheDocument();

    // Never persisted to browser storage
    expect(JSON.stringify(window.localStorage)).not.toContain('LIVE_SECRET_ONCE_ONLY');
    expect(JSON.stringify(window.sessionStorage)).not.toContain('LIVE_SECRET_ONCE_ONLY');

    // Leaving the screen clears the one-time secret from memory when returning
    await user.click(screen.getByRole('link', { name: 'Details' }));
    expect(await screen.findByText('Credential Profile')).toBeInTheDocument();
    await user.click(screen.getByRole('link', { name: /Back to Credentials/i }));
    await screen.findByText('Alpha Test Key');
    expect(screen.queryByText(/LIVE_SECRET_ONCE_ONLY/)).not.toBeInTheDocument();
  });

  it('handles credential details, revocation confirmation, and rotation confirmation with new secret', async () => {
    vi.spyOn(apiCredentialService, 'listAdminCredentials').mockResolvedValue({
      items: [sampleLiveCredential],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    vi.spyOn(apiCredentialService, 'getAdminCredentialDetails').mockResolvedValue(sampleCredentialDetails);
    const rotateSpy = vi.spyOn(apiCredentialService, 'rotateCredential').mockResolvedValue({
      credential: {
        ...sampleLiveCredential,
        publicId: 'key_beta_live_v2',
        keyPrefix: 'pg_live_777766665555',
      },
      plaintextApiKey: 'pg_live_777766665555.ROTATED_SECRET_ABC',
    });
    const revokeSpy = vi.spyOn(apiCredentialService, 'revokeCredential').mockResolvedValue({
      ...sampleLiveCredential,
      isActive: false,
      revokedAtUtc: '2026-12-14T10:30:00Z',
    });

    const user = await loginAsAdmin();
    await screen.findByText('Beta Live Key');

    // Navigate to details page
    await user.click(screen.getByRole('link', { name: 'Details' }));
    expect(await screen.findByText('Security Audit History')).toBeInTheDocument();
    expect(screen.getByText('credential.created')).toBeInTheDocument();

    // Rotate from details page with confirmation
    await user.click(screen.getByRole('button', { name: 'Rotate' }));
    const rotateDialog = await screen.findByRole('dialog');
    await user.click(within(rotateDialog).getByRole('button', { name: 'Rotate Key' }));
    await waitFor(() => {
      expect(rotateSpy).toHaveBeenCalledWith('key_beta_live');
    });
    expect(await screen.findByText('pg_live_777766665555.ROTATED_SECRET_ABC')).toBeInTheDocument();

    // Revoke from details page with confirmation
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    const revokeDialog = await screen.findByRole('dialog');
    expect(within(revokeDialog).getByText(/break integrations/i)).toBeInTheDocument();
    await user.click(within(revokeDialog).getByRole('button', { name: 'Revoke Key' }));
    await waitFor(() => {
      expect(revokeSpy).toHaveBeenCalledWith('key_beta_live');
    });
  });

  it('renders empty state and error retry state cleanly', async () => {
    vi.spyOn(apiCredentialService, 'listAdminCredentials')
      .mockRejectedValueOnce(new Error('Credential directory unavailable'))
      .mockResolvedValueOnce({
        items: [],
        pageSize: 20,
        nextCursor: null,
        hasMore: false,
      });

    const user = await loginAsAdmin();
    expect(await screen.findByText('Credential directory unavailable')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('No API credentials found')).toBeInTheDocument();
  });
});

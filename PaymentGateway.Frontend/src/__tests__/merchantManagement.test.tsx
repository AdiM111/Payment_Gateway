import { beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { ApiError } from '../services/api/apiErrorHandler';
import { apiClient } from '../services/apiClient';
import { merchantService } from '../services/merchantService';
import { paymentService } from '../services/paymentService';
import { systemService } from '../services/systemService';
import {
  filterAndSortMerchants,
  validateAndBuildMerchantRequest,
} from '../utils/merchantValidation';
import type { MerchantDto } from '../types/gateway';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

const activeMerchant: MerchantDto = {
  publicId: 'mrc_alpha_01',
  name: 'Alpha Commerce',
  status: 'Active',
  allowedCurrencies: ['USD', 'EUR'],
  defaultProvider: 'mock',
  maxPaymentAmountMinorUnits: 100000,
  allowedReturnDomains: ['checkout.alpha.test'],
  createdAtUtc: '2026-12-10T10:00:00Z',
  updatedAtUtc: null,
  contactPerson: 'Alice Morgan',
  email: 'alice@alpha.test',
  phone: '+1 415-555-0101',
  businessAddress: '500 Howard St, San Francisco, CA',
  businessType: 'Retail',
};

const suspendedMerchant: MerchantDto = {
  publicId: 'mrc_beta_02',
  name: 'Beta Retail',
  status: 'Suspended',
  allowedCurrencies: ['JPY'],
  defaultProvider: 'mock',
  maxPaymentAmountMinorUnits: null,
  allowedReturnDomains: [],
  createdAtUtc: '2026-12-12T10:00:00Z',
  updatedAtUtc: '2026-12-13T10:00:00Z',
  contactPerson: 'Bob Lee',
  email: 'bob@beta.test',
  phone: '+81 3-5555-0199',
  businessAddress: 'Minato City, Tokyo',
  businessType: 'E-Commerce',
};

const closedMerchant: MerchantDto = {
  publicId: 'mrc_closed_03',
  name: 'Closed Holdings',
  status: 'Closed',
  allowedCurrencies: ['USD'],
  defaultProvider: 'mock',
  maxPaymentAmountMinorUnits: null,
  allowedReturnDomains: [],
  createdAtUtc: '2026-12-01T10:00:00Z',
  updatedAtUtc: '2026-12-05T10:00:00Z',
};

describe('Phase 7.4 Merchant Management Unit & Integration Tests', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.history.pushState({}, '', '/admin/merchants');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 2.0,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 1.8 }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 6',
      environment: 'Development',
      utcNow: '2026-12-14T12:00:00Z',
      correlationId: 'corr-mrc',
    });
  });

  it('validates merchant form payloads against backend rules and filters/sorts lists cleanly', () => {
    expect(
      validateAndBuildMerchantRequest({
        name: '  ',
        currencies: 'USD',
        defaultProvider: 'mock',
        maxAmount: '',
        allowedDomains: '',
      }),
    ).toMatchObject({ valid: false, error: 'Merchant name is required.' });

    expect(
      validateAndBuildMerchantRequest({
        name: 'Valid Name',
        currencies: 'US1',
        defaultProvider: 'mock',
        maxAmount: '',
        allowedDomains: '',
      }),
    ).toMatchObject({ valid: false });

    expect(
      validateAndBuildMerchantRequest({
        name: 'Valid Name',
        currencies: 'USD',
        defaultProvider: 'mock',
        maxAmount: '-5',
        allowedDomains: '',
      }),
    ).toMatchObject({ valid: false });

    expect(
      validateAndBuildMerchantRequest({
        name: 'Valid Name',
        currencies: 'USD',
        defaultProvider: 'mock',
        maxAmount: '5000',
        allowedDomains: 'https://bad.com',
      }),
    ).toMatchObject({ valid: false });

    expect(
      validateAndBuildMerchantRequest({
        name: 'Valid Name',
        currencies: 'USD',
        defaultProvider: 'mock',
        maxAmount: '5000',
        allowedDomains: 'checkout.valid.com',
        email: 'bad-email',
      }),
    ).toMatchObject({ valid: false });

    expect(
      validateAndBuildMerchantRequest({
        name: 'Valid Name',
        currencies: 'USD',
        defaultProvider: 'mock',
        maxAmount: '5000',
        allowedDomains: 'checkout.valid.com',
        email: 'ops@valid.com',
        phone: 'not-valid-phone!',
      }),
    ).toMatchObject({ valid: false });

    expect(
      validateAndBuildMerchantRequest({
        name: 'Valid Name',
        currencies: 'USD',
        defaultProvider: 'mock',
        maxAmount: '5000',
        allowedDomains: 'checkout.valid.com',
        contactPerson: 'Jane Doe',
        email: 'ops@valid.com',
        phone: '+1 555-010-2000',
        businessAddress: '100 Market St',
        businessType: 'SaaS',
      }),
    ).toMatchObject({
      valid: true,
      payload: {
        name: 'Valid Name',
        contactPerson: 'Jane Doe',
        email: 'ops@valid.com',
        phone: '+1 555-010-2000',
        businessAddress: '100 Market St',
        businessType: 'SaaS',
      },
    });

    const list = [suspendedMerchant, activeMerchant];
    expect(
      filterAndSortMerchants(list, {
        search: 'alice@alpha',
        status: 'Active',
        fromDate: '2026-12-09',
        toDate: '2026-12-11',
        sortField: 'name',
        sortDirection: 'asc',
      }).map((m) => m.publicId),
    ).toEqual(['mrc_alpha_01']);

    expect(
      filterAndSortMerchants(list, {
        search: '',
        status: '',
        fromDate: '',
        toDate: '',
        sortField: 'name',
        sortDirection: 'desc',
      }).map((m) => m.name),
    ).toEqual(['Beta Retail', 'Alpha Commerce']);
  });

  it('supports server-side listing, search, status/date filter, sorting, cursor pagination, create, details summary, edit, and activate/deactivate', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [activeMerchant], pageSize: 1, nextCursor: null, hasMore: false },
    });

    const listSpy = vi
      .spyOn(merchantService, 'listMerchants')
      .mockImplementation(async (paramsOrPageSize) => {
        const params =
          typeof paramsOrPageSize === 'object' && paramsOrPageSize !== null
            ? paramsOrPageSize
            : { pageSize: paramsOrPageSize };

        if (params.status === 'Suspended') {
          return {
            items: [suspendedMerchant],
            pageSize: 20,
            nextCursor: null,
            hasMore: false,
          };
        }
        if (params.cursor === 'cursor_p2') {
          return {
            items: [closedMerchant],
            pageSize: 20,
            nextCursor: null,
            hasMore: false,
          };
        }
        return {
          items: [activeMerchant, suspendedMerchant],
          pageSize: 20,
          nextCursor: 'cursor_p2',
          hasMore: true,
        };
      });

    vi.spyOn(merchantService, 'createMerchant')
      .mockRejectedValueOnce(new ApiError("A merchant named 'Alpha Commerce' already exists.", 409, 'duplicate_merchant'))
      .mockResolvedValueOnce({
        ...activeMerchant,
        publicId: 'mrc_new_99',
        name: 'Gamma Payments',
        contactPerson: 'Grace Hopper',
        email: 'grace@gamma.test',
        phone: '+1 212-555-0144',
        businessAddress: '200 Hudson St, NY',
        businessType: 'Fintech',
      });

    vi.spyOn(merchantService, 'getMerchant').mockResolvedValue({
      ...activeMerchant,
      publicId: 'mrc_new_99',
      name: 'Gamma Payments',
      contactPerson: 'Grace Hopper',
      email: 'grace@gamma.test',
      phone: '+1 212-555-0144',
      businessAddress: '200 Hudson St, NY',
      businessType: 'Fintech',
    });

    vi.spyOn(merchantService, 'getMerchantPaymentSummary').mockResolvedValue({
      merchantPublicId: 'mrc_new_99',
      merchantName: 'Gamma Payments',
      merchantStatus: 'Active',
      fromUtc: null,
      toUtc: null,
      totalPayments: 4,
      successfulPayments: 3,
      failedPayments: 1,
      pendingPayments: 0,
      cancelledPayments: 0,
      paymentSuccessRate: 75.0,
      totalRefunds: 1,
      succeededRefunds: 1,
      pendingRefunds: 0,
      failedRefunds: 0,
      cancelledRefunds: 0,
      lastPaymentAtUtc: '2026-12-15T11:00:00Z',
      volumeByCurrency: [
        {
          currency: 'USD',
          paymentCount: 4,
          successfulPaymentCount: 3,
          capturedMinorUnits: 12500,
          refundedMinorUnits: 2500,
        },
      ],
      refundsByCurrency: [
        {
          currency: 'USD',
          totalCount: 1,
          succeededCount: 1,
          pendingCount: 0,
          failedCount: 0,
          succeededMinorUnits: 2500,
          pendingMinorUnits: 0,
        },
      ],
    });

    vi.spyOn(paymentService, 'listAdminPayments').mockResolvedValue({
      items: [],
      pageSize: 10,
      nextCursor: null,
      hasMore: false,
    });

    vi.spyOn(merchantService, 'updateMerchant').mockResolvedValue({
      ...activeMerchant,
      publicId: 'mrc_new_99',
      name: 'Gamma Payments Updated',
      contactPerson: 'Grace Hopper',
      email: 'grace@gamma.test',
      phone: '+1 212-555-0144',
      businessAddress: '200 Hudson St, NY',
      businessType: 'Fintech',
    });

    vi.spyOn(merchantService, 'deactivateMerchant').mockResolvedValue({
      ...activeMerchant,
      publicId: 'mrc_new_99',
      name: 'Gamma Payments',
      status: 'Suspended',
    });

    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    // Page 1 loaded with both merchants & contact metadata, with no warning banner
    expect(await screen.findByText('Alpha Commerce')).toBeInTheDocument();
    expect(screen.getByText('alice@alpha.test')).toBeInTheDocument();
    expect(screen.queryByText(/Backend DTO & server-side query scope/i)).not.toBeInTheDocument();

    // Server-side filter by status triggers API request with status=Suspended
    await user.selectOptions(screen.getByLabelText('Filter by merchant status'), 'Suspended');
    await waitFor(() => {
      expect(listSpy).toHaveBeenCalledWith(
        expect.objectContaining({ status: 'Suspended', cursor: null }),
        expect.anything(),
      );
    });
    expect(screen.queryByText('Alpha Commerce')).not.toBeInTheDocument();
    expect(screen.getByText('Beta Retail')).toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText('Filter by merchant status'), '');
    await screen.findByText('Alpha Commerce');

    // Cursor pagination Next -> loads page 2 via cursor
    await user.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('Closed Holdings')).toBeInTheDocument();
    expect(listSpy).toHaveBeenLastCalledWith(
      expect.objectContaining({ pageSize: 20, cursor: 'cursor_p2' }),
      expect.anything(),
    );

    // Go to dedicated Create Merchant route & fill full profile
    await user.click(screen.getByRole('link', { name: /Register Page/i }));
    expect(await screen.findByRole('heading', { name: 'Register Merchant' })).toBeInTheDocument();
    expect(screen.queryByText(/Supported backend registration fields/i)).not.toBeInTheDocument();

    // Duplicate 409 Conflict handling (rendered in form error banner + toast)
    await user.type(screen.getByLabelText('Merchant Name'), 'Alpha Commerce');
    await user.click(screen.getByRole('button', { name: 'Create Merchant' }));
    const dupErrors = await screen.findAllByText(
      /A merchant named 'Alpha Commerce' already exists/i,
    );
    expect(dupErrors.length).toBeGreaterThanOrEqual(1);

    // Create valid merchant with business contact metadata -> redirects to details page
    await user.clear(screen.getByLabelText('Merchant Name'));
    await user.type(screen.getByLabelText('Merchant Name'), 'Gamma Payments');
    await user.type(screen.getByLabelText(/Contact Person/i), 'Grace Hopper');
    await user.type(screen.getByLabelText(/Contact Email/i), 'grace@gamma.test');
    await user.type(screen.getByLabelText(/Phone/i), '+1 212-555-0144');
    await user.type(screen.getByLabelText(/Business Address/i), '200 Hudson St, NY');
    await user.type(screen.getByLabelText(/Business Type/i), 'Fintech');
    await user.click(screen.getByRole('button', { name: 'Create Merchant' }));

    expect(await screen.findByText('Tenant ID: mrc_new_99')).toBeInTheDocument();
    expect(screen.getByText('Grace Hopper')).toBeInTheDocument();
    expect(screen.getByText('grace@gamma.test')).toBeInTheDocument();
    expect(screen.getByText('Fintech')).toBeInTheDocument();
    expect(await screen.findByText('$125.00')).toBeInTheDocument();
    expect(screen.getByText('Success rate: 75%')).toBeInTheDocument();
    expect(screen.queryByText(/Per-merchant payment summary & contact metadata unavailable/i)).not.toBeInTheDocument();

    // Deactivate from Details page with ConfirmDialog
    await user.click(screen.getByRole('button', { name: 'Deactivate' }));
    const confirmDialog = await screen.findByRole('dialog');
    await user.click(within(confirmDialog).getByRole('button', { name: 'Deactivate' }));
    await waitFor(() => {
      expect(merchantService.deactivateMerchant).toHaveBeenCalledWith('mrc_new_99');
    });

    // Navigate to Edit Merchant page & save update
    await user.click(screen.getByRole('link', { name: /Edit Merchant/i }));
    const nameInput = await screen.findByLabelText('Merchant Name');
    await user.clear(nameInput);
    await user.type(nameInput, 'Gamma Payments Updated');
    await user.click(screen.getByRole('button', { name: 'Save Changes' }));
    await waitFor(() => {
      expect(merchantService.updateMerchant).toHaveBeenCalledWith(
        'mrc_new_99',
        expect.objectContaining({ name: 'Gamma Payments Updated' }),
      );
    });
  });

  it('blocks unauthorized unauthenticated users (401) and non-Admin roles (403) and enforces Closed immutability', async () => {
    const user = userEvent.setup();

    // Unauthenticated redirect on /admin/merchants/new
    window.history.pushState({}, '', '/admin/merchants/new');
    render(<App />);
    expect(await screen.findByText('Payment Gateway Console')).toBeInTheDocument();

    // Non-Admin Merchant credential receives 403 Forbidden on /admin/merchants/new
    vi.spyOn(apiClient, 'get').mockResolvedValueOnce({
      data: {
        merchantPublicId: 'mrc_x',
        name: 'Merchant Only',
        status: 'Active',
        allowedCurrencies: ['USD'],
        credentialPublicId: 'cred_x',
        scopes: ['payments:read'],
      },
    });
    await user.click(screen.getByRole('tab', { name: /Merchant API Key/i }));
    await user.type(screen.getByLabelText(/Merchant API Key/i), 'pg_test_x.secret');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    expect(
      await screen.findByRole('heading', { name: /403 Forbidden — Insufficient Backend Permissions/i }),
    ).toBeInTheDocument();

    // Closed merchant cannot be updated
    cleanup();
    vi.spyOn(apiClient, 'get').mockResolvedValue({
      data: { items: [closedMerchant], pageSize: 1, nextCursor: null, hasMore: false },
    });
    vi.spyOn(merchantService, 'getMerchant').mockResolvedValue(closedMerchant);

    window.history.pushState({}, '', '/admin/merchants/mrc_closed_03/edit');
    render(<App />);
    await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
    await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-key');
    await user.click(screen.getByRole('button', { name: /Sign In/i }));

    expect(await screen.findByText(/Immutable Closed Merchant/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save Changes' })).toBeDisabled();
  });
});

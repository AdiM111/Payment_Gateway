import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ToastProvider } from '../contexts/ToastContext';
import { PaymentsPage } from '../pages/Payments/PaymentsPage';
import { paymentService } from '../services/paymentService';
import type { PaymentDto } from '../types/gateway';

vi.mock('../contexts/AuthContext', () => ({
  useAuth: () => ({
    isAdmin: false,
    isMerchant: true,
    hasScope: (scope: string) => ['payments:read', 'payments:write'].includes(scope),
    merchantProfile: {
      merchantPublicId: 'merch_rzp_1',
      name: 'Razorpay Sandbox Store',
      status: 'Active',
      allowedCurrencies: ['INR'],
      credentialPublicId: 'cred_rzp_1',
      scopes: ['payments:read', 'payments:write'],
    },
  }),
}));

vi.mock('../services/merchantService', () => ({
  merchantService: {
    listMerchants: vi.fn(),
  },
}));

vi.mock('../services/paymentService', () => ({
  paymentService: {
    listPayments: vi.fn(),
    createPayment: vi.fn(),
    verifyPayment: vi.fn(),
    listAdminPayments: vi.fn(),
    getAdminPaymentDetails: vi.fn(),
    getPayment: vi.fn(),
    authorizePayment: vi.fn(),
    capturePayment: vi.fn(),
    cancelPayment: vi.fn(),
  },
}));

const sampleOrderPayment: PaymentDto = {
  publicId: 'pay_gw_rzp_ui_1',
  merchantReference: 'ORD-UI-RZP-1',
  amount: 50000,
  currency: 'INR',
  capturedAmount: 0,
  refundedAmount: 0,
  status: 'RequiresAction',
  provider: 'razorpay',
  providerReference: 'order_RzpUi1',
  providerOrderId: 'order_RzpUi1',
  providerStatus: 'created',
  description: 'Sandbox order test',
  returnUrl: null,
  nextActionUrl: null,
  metadata: null,
  failureCode: null,
  failureReason: null,
  createdAtUtc: '2026-12-15T06:00:00Z',
  authorizedAtUtc: null,
  capturedAtUtc: null,
  cancelledAtUtc: null,
  failedAtUtc: null,
  attempts: [],
  isSimulatedProvider: false,
  checkout: {
    provider: 'razorpay',
    orderId: 'order_RzpUi1',
    publishableKeyId: 'rzp_test_ui_public_only',
    amountMinorUnits: 50000,
    currency: 'INR',
    checkoutScriptUrl: 'https://checkout.razorpay.com/v1/checkout.js',
    mode: 'sandbox',
  },
};

describe('Phase 7.13 Razorpay Checkout & Verification Integration', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(paymentService.listPayments).mockResolvedValue({
      items: [],
      pageSize: 20,
      nextCursor: null,
      hasMore: false,
    });
    delete window.Razorpay;
  });

  it('opens official Razorpay checkout modal with order_id and submits backend signature verification', async () => {
    vi.mocked(paymentService.createPayment).mockResolvedValue(sampleOrderPayment);
    vi.mocked(paymentService.verifyPayment).mockResolvedValue({
      ...sampleOrderPayment,
      status: 'Authorized',
      providerReference: 'pay_RzpSdk999',
      providerStatus: 'authorized',
      authorizedAtUtc: '2026-12-15T06:01:00Z',
    });

    const openMock = vi.fn();
    let capturedOptions: Record<string, unknown> = {};
    window.Razorpay = class MockRazorpaySdk {
      constructor(opts: Record<string, unknown>) {
        capturedOptions = opts;
      }
      open = () => {
        openMock();
        const handler = capturedOptions.handler as (res: Record<string, string>) => void;
        handler({
          razorpay_order_id: 'order_RzpUi1',
          razorpay_payment_id: 'pay_RzpSdk999',
          razorpay_signature: 'valid_hmac_hex_signature',
        });
      };
      on = vi.fn();
    } as unknown as typeof window.Razorpay;

    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/admin/payments']}>
        <ToastProvider>
          <Routes>
            <Route path="/admin/payments" element={<PaymentsPage />} />
          </Routes>
        </ToastProvider>
      </MemoryRouter>,
    );

    const createBtn = await screen.findByRole('button', { name: /Create Payment/i });
    await user.click(createBtn);

    const submitBtn = await screen.findByRole('button', { name: /Submit Payment/i });
    await user.click(submitBtn);

    // Expect Razorpay Checkout modal with order_id & non-secret public KeyId
    expect(await screen.findByText('Razorpay Checkout')).toBeInTheDocument();
    expect(screen.getByText('order_RzpUi1')).toBeInTheDocument();
    expect(screen.getByText(/HMAC-SHA256 verification required/i)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /Launch Razorpay Checkout/i }));

    await waitFor(() => {
      expect(openMock).toHaveBeenCalledTimes(1);
      expect(paymentService.verifyPayment).toHaveBeenCalledWith('pay_gw_rzp_ui_1', {
        providerOrderId: 'order_RzpUi1',
        providerPaymentId: 'pay_RzpSdk999',
        providerSignature: 'valid_hmac_hex_signature',
      });
    });

    expect(capturedOptions.key).toBe('rzp_test_ui_public_only');
    expect(capturedOptions.order_id).toBe('order_RzpUi1');
    expect(await screen.findByText(/payment status is now Authorized/i)).toBeInTheDocument();
  });

  it('handles checkout modal dismissal safely without confirming payment', async () => {
    vi.mocked(paymentService.createPayment).mockResolvedValue(sampleOrderPayment);

    window.Razorpay = class DismissedRazorpaySdk {
      private readonly opts: Record<string, unknown>;
      constructor(opts: Record<string, unknown>) {
        this.opts = opts;
      }
      open = () => {
        const modal = this.opts.modal as { ondismiss?: () => void };
        modal?.ondismiss?.();
      };
      on = vi.fn();
    } as unknown as typeof window.Razorpay;

    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/admin/payments']}>
        <ToastProvider>
          <Routes>
            <Route path="/admin/payments" element={<PaymentsPage />} />
          </Routes>
        </ToastProvider>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: /Create Payment/i }));
    await user.click(await screen.findByRole('button', { name: /Submit Payment/i }));
    await user.click(await screen.findByRole('button', { name: /Launch Razorpay Checkout/i }));

    expect(await screen.findByText(/Checkout dismissed before completion/i)).toBeInTheDocument();
    expect(paymentService.verifyPayment).not.toHaveBeenCalled();
  });
});

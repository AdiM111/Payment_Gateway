import { useState } from 'react';
import { CreditCard, ShieldCheck } from 'lucide-react';
import { ErrorBanner, Modal, StatusBadge } from '../common';
import { ApiError } from '../../services/api/apiErrorHandler';
import { paymentService } from '../../services/paymentService';
import type { PaymentDto } from '../../types/gateway';
import { formatMinorUnits, getStatusBadgeVariant } from '../../utils/formatters';
import { launchRazorpayCheckout } from '../../utils/razorpayCheckout';

interface RazorpayCheckoutModalProps {
  payment: PaymentDto | null;
  onClose: () => void;
  onUpdated: (updated: PaymentDto) => void;
}

export function RazorpayCheckoutModal({
  payment,
  onClose,
  onUpdated,
}: RazorpayCheckoutModalProps) {
  const [busy, setBusy] = useState(false);
  const [checkoutError, setCheckoutError] = useState<string | null>(null);
  const [statusNote, setStatusNote] = useState<string | null>(null);

  if (!payment || !payment.checkout) {
    return null;
  }

  const checkout = payment.checkout;

  const handleLaunch = async () => {
    setBusy(true);
    setCheckoutError(null);
    setStatusNote(null);

    try {
      const sdkOutcome = await launchRazorpayCheckout(checkout, payment.description);
      if (sdkOutcome.status === 'cancelled') {
        setStatusNote(
          'Checkout dismissed before completion. Payment status remains RequiresAction until paid or cancelled.',
        );
        return;
      }

      if (sdkOutcome.status === 'failed') {
        setCheckoutError(`${sdkOutcome.code}: ${sdkOutcome.description}`);
        return;
      }

      // Never trust browser callback status; verify signature and status server-side.
      const verified = await paymentService.verifyPayment(payment.publicId, {
        providerOrderId: sdkOutcome.payload.razorpay_order_id,
        providerPaymentId: sdkOutcome.payload.razorpay_payment_id,
        providerSignature: sdkOutcome.payload.razorpay_signature,
      });

      onUpdated(verified);
      if (verified.status === 'Processing') {
        setStatusNote(
          'Signature verified. Final provider status confirmation is pending; reconciliation or webhook will finalize it.',
        );
      } else {
        setStatusNote(`Server verification completed: payment status is now ${verified.status}.`);
      }
    } catch (err) {
      setCheckoutError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Unable to complete Razorpay checkout verification.',
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={Boolean(payment)}
      title="Razorpay Checkout"
      onClose={() => !busy && onClose()}
    >
      <div style={{ display: 'flex', flexDirection: 'column', gap: '14px' }}>
        <div
          style={{
            display: 'flex',
            alignItems: 'center',
            gap: '8px',
            padding: '10px 12px',
            borderRadius: '8px',
            background: 'var(--bg-subtle, rgba(148, 163, 184, 0.1))',
            fontSize: '0.88rem',
          }}
        >
          <ShieldCheck size={16} />
          <span>
            Mode: <strong className="mono">{checkout.mode.toUpperCase()}</strong> · Server-side
            HMAC-SHA256 verification required before payment confirmation.
          </span>
        </div>

        <dl className="detail-grid">
          <div>
            <dt className="text-muted">Gateway Payment ID</dt>
            <dd className="mono">{payment.publicId}</dd>
          </div>
          <div>
            <dt className="text-muted">Razorpay Order ID</dt>
            <dd className="mono">{checkout.orderId}</dd>
          </div>
          <div>
            <dt className="text-muted">Amount</dt>
            <dd className="mono">
              {formatMinorUnits(checkout.amountMinorUnits, checkout.currency)} ({checkout.currency})
            </dd>
          </div>
          <div>
            <dt className="text-muted">Current Status</dt>
            <dd>
              <StatusBadge
                label={payment.status}
                variant={getStatusBadgeVariant(payment.status)}
              />
            </dd>
          </div>
        </dl>

        {checkoutError && <ErrorBanner title="Checkout Error" message={checkoutError} />}
        {statusNote && (
          <p
            style={{
              margin: 0,
              padding: '10px 12px',
              borderRadius: '8px',
              background: 'rgba(59, 130, 246, 0.1)',
              fontSize: '0.9rem',
            }}
          >
            {statusNote}
          </p>
        )}

        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose} disabled={busy}>
            Close
          </button>
          <button
            type="button"
            className="btn btn-primary"
            onClick={() => void handleLaunch()}
            disabled={busy || payment.status === 'Authorized' || payment.status === 'Captured'}
          >
            <CreditCard size={15} />
            <span>{busy ? 'Processing & Verifying...' : 'Launch Razorpay Checkout'}</span>
          </button>
        </div>
      </div>
    </Modal>
  );
}

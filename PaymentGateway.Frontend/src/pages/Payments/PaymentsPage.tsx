import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { Plus, RefreshCw } from 'lucide-react';
import {
  Card,
  ErrorBanner,
  Modal,
  PageHeader,
} from '../../components/common';
import {
  PaymentFiltersBar,
  type PaymentFilterValues,
} from '../../components/payments/PaymentFiltersBar';
import {
  PaymentsTable,
  type UnifiedPaymentRow,
} from '../../components/payments/PaymentsTable';
import { RazorpayCheckoutModal } from '../../components/payments/RazorpayCheckoutModal';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { paymentService } from '../../services/paymentService';
import type { CreatePaymentRequest, MerchantDto, PaymentDto } from '../../types/gateway';

const FORBIDDEN_METADATA_KEYS = ['pan', 'cardnumber', 'card_number', 'cvv', 'cvc', 'cvv2'];

export function PaymentsPage() {
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();

  const canReadMerchantPayments = isMerchant && hasScope('payments:read');
  const canCreateMerchantPayment = !isAdmin && isMerchant && hasScope('payments:write');
  const canAccess = isAdmin || canReadMerchantPayments;

  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [rows, setRows] = useState<UnifiedPaymentRow[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const initialSearch = searchParams.get('merchantReference') ?? searchParams.get('q') ?? '';
  const [draftFilters, setDraftFilters] = useState<PaymentFilterValues>({
    search: initialSearch,
    status: '',
    merchantId: '',
    minAmount: '',
    maxAmount: '',
    fromUtc: '',
    toUtc: '',
    sortBy: 'createdAtUtc',
    sortDirection: 'desc',
  });
  const [appliedFilters, setAppliedFilters] = useState<PaymentFilterValues>(draftFilters);

  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  // Merchant create modal (only shown in merchant-only write sessions, keeping Admin strictly read-only)
  const [createOpen, setCreateOpen] = useState(false);
  const [amountInput, setAmountInput] = useState('1000');
  const [currencyInput, setCurrencyInput] = useState(
    merchantProfile?.allowedCurrencies[0] ?? 'USD',
  );
  const [merchantRefInput, setMerchantRefInput] = useState('');
  const [descriptionInput, setDescriptionInput] = useState('');
  const [returnUrlInput, setReturnUrlInput] = useState('');
  const [captureImmediately, setCaptureImmediately] = useState(false);
  const [metaKeyInput, setMetaKeyInput] = useState('');
  const [metaValueInput, setMetaValueInput] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [checkoutPayment, setCheckoutPayment] = useState<PaymentDto | null>(null);

  // Load merchants for Admin dropdown filter
  useEffect(() => {
    if (!isAdmin) return;
    const controller = new AbortController();
    merchantService
      .listMerchants(100, null, controller.signal)
      .then((res) => setMerchants(res.items))
      .catch(() => {
        // Non-fatal
      });
    return () => controller.abort();
  }, [isAdmin]);

  const loadPayments = useCallback(
    async (cursor: string | null, filters: PaymentFilterValues, signal?: AbortSignal) => {
      if (!canAccess) return;
      setLoading(true);
      setError(null);

      try {
        if (isAdmin) {
          const minAmount = filters.minAmount.trim() ? Number(filters.minAmount.trim()) : null;
          const maxAmount = filters.maxAmount.trim() ? Number(filters.maxAmount.trim()) : null;

          const res = await paymentService.listAdminPayments(
            {
              pageSize: 20,
              cursor,
              search: filters.search.trim() || undefined,
              status: filters.status || undefined,
              merchantId: filters.merchantId || undefined,
              minAmount: minAmount !== null && Number.isFinite(minAmount) ? minAmount : null,
              maxAmount: maxAmount !== null && Number.isFinite(maxAmount) ? maxAmount : null,
              fromUtc: filters.fromUtc ? new Date(filters.fromUtc).toISOString() : undefined,
              toUtc: filters.toUtc ? new Date(filters.toUtc).toISOString() : undefined,
              sortBy: filters.sortBy,
              sortDirection: filters.sortDirection,
            },
            signal,
          );

          setRows(
            res.items.map((p) => ({
              publicId: p.publicId,
              merchantPublicId: p.merchantPublicId,
              merchantName: p.merchantName,
              merchantReference: p.merchantReference,
              amount: p.amount,
              currency: p.currency,
              status: p.status,
              provider: p.provider,
              providerReference: p.providerReference,
              createdAtUtc: p.createdAtUtc,
              updatedAtUtc: p.updatedAtUtc,
              isSimulatedProvider: p.isSimulatedProvider,
            })),
          );
          setNextCursor(res.nextCursor);
          setHasMore(res.hasMore);
        } else {
          const res = await paymentService.listPayments(
            {
              pageSize: 20,
              cursor,
              status: filters.status || undefined,
              merchantReference: filters.search.trim() || undefined,
              fromUtc: filters.fromUtc ? new Date(filters.fromUtc).toISOString() : undefined,
              toUtc: filters.toUtc ? new Date(filters.toUtc).toISOString() : undefined,
            },
            signal,
          );

          setRows(
            res.items.map((p) => ({
              publicId: p.publicId,
              merchantPublicId: merchantProfile?.merchantPublicId,
              merchantName: merchantProfile?.name ?? 'Authenticated Merchant',
              merchantReference: p.merchantReference,
              amount: p.amount,
              currency: p.currency,
              status: p.status,
              provider: p.provider,
              providerReference: p.providerReference,
              createdAtUtc: p.createdAtUtc,
              updatedAtUtc:
                p.capturedAtUtc ??
                p.authorizedAtUtc ??
                p.cancelledAtUtc ??
                p.failedAtUtc ??
                null,
              isSimulatedProvider: p.isSimulatedProvider,
            })),
          );
          setNextCursor(res.nextCursor);
          setHasMore(res.hasMore);
        }
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load payments.');
        }
      } finally {
        setLoading(false);
      }
    },
    [canAccess, isAdmin, merchantProfile],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadPayments(currentCursor, appliedFilters, controller.signal);
    return () => controller.abort();
  }, [loadPayments, currentCursor, appliedFilters]);

  const handleApplyFilters = (e: FormEvent) => {
    e.preventDefault();
    if (
      draftFilters.minAmount.trim() &&
      draftFilters.maxAmount.trim() &&
      Number(draftFilters.minAmount) > Number(draftFilters.maxAmount)
    ) {
      setError('Minimum amount cannot exceed maximum amount.');
      return;
    }
    setCursorHistory([null]);
    setCurrentCursor(null);
    setAppliedFilters({ ...draftFilters });
  };

  const handleResetFilters = () => {
    const reset: PaymentFilterValues = {
      search: '',
      status: '',
      merchantId: '',
      minAmount: '',
      maxAmount: '',
      fromUtc: '',
      toUtc: '',
      sortBy: 'createdAtUtc',
      sortDirection: 'desc',
    };
    setDraftFilters(reset);
    setAppliedFilters(reset);
    setCursorHistory([null]);
    setCurrentCursor(null);
  };

  const handleCreateSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setFormError(null);

    const parsedAmount = Number(amountInput);
    if (!Number.isInteger(parsedAmount) || parsedAmount <= 0) {
      setFormError('Amount must be a positive integer in minor units.');
      return;
    }

    const currency = currencyInput.trim().toUpperCase();
    if (!/^[A-Z]{3}$/.test(currency)) {
      setFormError('Currency must be a valid 3-letter ISO 4217 code.');
      return;
    }

    let metadata: Record<string, string> | null = null;
    if (metaKeyInput.trim()) {
      const normalizedKey = metaKeyInput.trim().toLowerCase();
      if (FORBIDDEN_METADATA_KEYS.some((bad) => normalizedKey.includes(bad))) {
        setFormError('Raw card numbers and CVV values are strictly prohibited.');
        return;
      }
      metadata = { [metaKeyInput.trim()]: metaValueInput.trim() };
    }

    const request: CreatePaymentRequest = {
      amount: parsedAmount,
      currency,
      merchantReference: merchantRefInput.trim() || null,
      description: descriptionInput.trim() || null,
      returnUrl: returnUrlInput.trim() || null,
      metadata,
      captureImmediately,
    };

    setSubmitting(true);
    try {
      const created = await paymentService.createPayment(request);
      notify('success', 'Payment created', `Payment ${created.publicId} is ${created.status}.`);
      setCreateOpen(false);
      if (created.status === 'RequiresAction' && created.checkout?.provider === 'razorpay') {
        setCheckoutPayment(created);
      }
      await loadPayments(currentCursor, appliedFilters);
    } catch (err) {
      setFormError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Payment creation failed.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Payments"
        subtitle={
          isAdmin
            ? 'Cross-merchant read-only payment monitoring with server-side search, filters, and lifecycle inspection.'
            : 'Inspect merchant payment intents and lifecycle state.'
        }
        actions={
          <div className="row-actions">
            {canAccess && (
              <button
                type="button"
                className="btn"
                onClick={() => void loadPayments(currentCursor, appliedFilters)}
                disabled={loading}
              >
                <RefreshCw size={15} />
                <span>Refresh</span>
              </button>
            )}
            {canCreateMerchantPayment && (
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => {
                  setFormError(null);
                  setCurrencyInput(merchantProfile?.allowedCurrencies[0] ?? 'USD');
                  setCreateOpen(true);
                }}
              >
                <Plus size={15} />
                <span>Create Payment</span>
              </button>
            )}
          </div>
        }
      />

      <PaymentFiltersBar
        values={draftFilters}
        isAdmin={isAdmin}
        merchants={merchants}
        onChange={setDraftFilters}
        onApply={handleApplyFilters}
        onReset={handleResetFilters}
      />

      {error && (
        <ErrorBanner
          message={error}
          onRetry={() => void loadPayments(currentCursor, appliedFilters)}
        />
      )}

      <Card title={isAdmin ? 'Cross-Merchant Payment Records (Read-Only)' : 'Payment Records'}>
        <PaymentsTable
          rows={rows}
          loading={loading}
          onViewDetails={(id) => navigate(`/admin/payments/${id}`)}
        />

        <div className="pagination-bar">
          <button
            type="button"
            className="btn btn-sm"
            disabled={cursorHistory.length <= 1 || loading}
            onClick={() => {
              const updated = cursorHistory.slice(0, -1);
              setCursorHistory(updated);
              setCurrentCursor(updated[updated.length - 1] ?? null);
            }}
          >
            Previous
          </button>
          <span className="text-muted">
            Page {cursorHistory.length} · Showing {rows.length} payment(s)
          </span>
          <button
            type="button"
            className="btn btn-sm"
            disabled={!hasMore || !nextCursor || loading}
            onClick={() => {
              if (!nextCursor) return;
              setCursorHistory((prev) => [...prev, nextCursor]);
              setCurrentCursor(nextCursor);
            }}
          >
            Next
          </button>
        </div>
      </Card>

      <Modal
        open={createOpen}
        title="Create Payment"
        onClose={() => !submitting && setCreateOpen(false)}
      >
        <form className="stack-form" onSubmit={handleCreateSubmit}>
          {formError && <ErrorBanner title="Validation or API error" message={formError} />}

          <div className="two-col-grid">
            <label className="form-field">
              <span>Amount (minor units)</span>
              <input
                type="number"
                min={1}
                step={1}
                className="input-control"
                value={amountInput}
                onChange={(e) => setAmountInput(e.target.value)}
                required
              />
            </label>
            <label className="form-field">
              <span>Currency (ISO 4217)</span>
              <input
                type="text"
                maxLength={3}
                className="input-control mono"
                value={currencyInput}
                onChange={(e) => setCurrencyInput(e.target.value.toUpperCase())}
                required
              />
            </label>
          </div>

          <label className="form-field">
            <span>Merchant Reference (optional)</span>
            <input
              type="text"
              className="input-control"
              placeholder="ORD-2026-0001"
              value={merchantRefInput}
              onChange={(e) => setMerchantRefInput(e.target.value)}
            />
          </label>

          <label className="form-field">
            <span>Description (optional)</span>
            <input
              type="text"
              className="input-control"
              placeholder="Invoice payment"
              value={descriptionInput}
              onChange={(e) => setDescriptionInput(e.target.value)}
            />
          </label>

          <label className="form-field">
            <span>Return URL (optional)</span>
            <input
              type="url"
              className="input-control"
              placeholder="https://merchant.example/return"
              value={returnUrlInput}
              onChange={(e) => setReturnUrlInput(e.target.value)}
            />
          </label>

          <div className="two-col-grid">
            <label className="form-field">
              <span>Metadata Key (optional)</span>
              <input
                type="text"
                className="input-control"
                placeholder="orderType"
                value={metaKeyInput}
                onChange={(e) => setMetaKeyInput(e.target.value)}
              />
            </label>
            <label className="form-field">
              <span>Metadata Value</span>
              <input
                type="text"
                className="input-control"
                placeholder="subscription"
                value={metaValueInput}
                onChange={(e) => setMetaValueInput(e.target.value)}
              />
            </label>
          </div>

          <label className="checkbox-pill">
            <input
              type="checkbox"
              checked={captureImmediately}
              onChange={(e) => setCaptureImmediately(e.target.checked)}
            />
            <span>Capture immediately when supported by provider</span>
          </label>

          <div className="form-actions">
            <button
              type="button"
              className="btn"
              onClick={() => setCreateOpen(false)}
              disabled={submitting}
            >
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={submitting}>
              {submitting ? 'Submitting...' : 'Submit Payment'}
            </button>
          </div>
        </form>
      </Modal>

      <RazorpayCheckoutModal
        payment={checkoutPayment}
        onClose={() => setCheckoutPayment(null)}
        onUpdated={(updated) => {
          setCheckoutPayment(updated);
          notify('success', 'Payment verified', `Payment ${updated.publicId} is ${updated.status}.`);
          void loadPayments(currentCursor, appliedFilters);
        }}
      />
    </div>
  );
}

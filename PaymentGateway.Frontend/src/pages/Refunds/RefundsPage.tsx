import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { Eye, Plus, RefreshCw, Search } from 'lucide-react';
import {
  Card,
  ConfirmDialog,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { paymentService } from '../../services/paymentService';
import { refundService } from '../../services/refundService';
import type {
  AdminPaymentDetailsDto,
  AdminPaymentSummaryDto,
  AdminRefundPageResult,
  AdminRefundSummaryDto,
  MerchantDto,
  PaymentDto,
  RefundDto,
} from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

interface AdminRefundFilterState {
  search: string;
  status: string;
  merchantId: string;
  fromUtc: string;
  toUtc: string;
  sortBy: 'createdAtUtc' | 'amount' | 'status';
  sortDirection: 'asc' | 'desc';
}

const INITIAL_ADMIN_FILTERS: AdminRefundFilterState = {
  search: '',
  status: '',
  merchantId: '',
  fromUtc: '',
  toUtc: '',
  sortBy: 'createdAtUtc',
  sortDirection: 'desc',
};

export function RefundsPage() {
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();

  const canAccessAdmin = isAdmin;
  const canReadMerchantRefunds = !isAdmin && isMerchant && hasScope('refunds:read');
  const canInitiateRefund = isAdmin || (isMerchant && hasScope('refunds:write'));

  // Admin state
  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [eligiblePayments, setEligiblePayments] = useState<AdminPaymentSummaryDto[]>([]);
  const [adminPage, setAdminPage] = useState<AdminRefundPageResult | null>(null);
  const [draftFilters, setDraftFilters] = useState<AdminRefundFilterState>(INITIAL_ADMIN_FILTERS);
  const [appliedFilters, setAppliedFilters] = useState<AdminRefundFilterState>(INITIAL_ADMIN_FILTERS);

  // Merchant-only fallback state
  const [merchantPayments, setMerchantPayments] = useState<PaymentDto[]>([]);
  const [selectedPaymentId, setSelectedPaymentId] = useState('');
  const [merchantRefunds, setMerchantRefunds] = useState<RefundDto[]>([]);
  const [directRefundId, setDirectRefundId] = useState('');
  const [statusFilter, setStatusFilter] = useState('');

  // Shared pagination & loading state
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  // Initiate Refund workflow state
  const [createOpen, setCreateOpen] = useState(false);
  const [targetPaymentId, setTargetPaymentId] = useState('');
  const [targetPaymentDetail, setTargetPaymentDetail] = useState<AdminPaymentDetailsDto | null>(null);
  const [loadingTargetPayment, setLoadingTargetPayment] = useState(false);
  const [refundAmountInput, setRefundAmountInput] = useState('');
  const [refundReasonInput, setRefundReasonInput] = useState('');
  const [refundMerchantRefInput, setRefundMerchantRefInput] = useState('');
  const [createError, setCreateError] = useState<string | null>(null);
  const [confirmSubmitOpen, setConfirmSubmitOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);

  // Load merchants + eligible captured/partially refunded payments for Admin Initiate Refund dropdown
  useEffect(() => {
    if (!canAccessAdmin) return;
    const controller = new AbortController();

    merchantService
      .listMerchants(100, null, controller.signal)
      .then((res) => setMerchants(res.items))
      .catch(() => {});

    paymentService
      .listAdminPayments({ pageSize: 50 }, controller.signal)
      .then((res) => {
        const eligible = res.items.filter(
          (p) =>
            (p.status === 'Captured' || p.status === 'PartiallyRefunded') &&
            p.capturedAmount > p.refundedAmount,
        );
        setEligiblePayments(eligible);
      })
      .catch(() => {});

    return () => controller.abort();
  }, [canAccessAdmin]);

  // Support Topbar quick lookup (?refundId=...)
  useEffect(() => {
    const refundIdParam = searchParams.get('refundId');
    if (!refundIdParam) return;
    const nextParams = new URLSearchParams(searchParams);
    nextParams.delete('refundId');
    setSearchParams(nextParams, { replace: true });
    navigate(`/admin/refunds/${encodeURIComponent(refundIdParam)}`);
  }, [searchParams, setSearchParams, navigate]);

  const loadAdminRefunds = useCallback(
    async (cursor: string | null, filters: AdminRefundFilterState, signal?: AbortSignal) => {
      if (!canAccessAdmin) return;
      setLoading(true);
      setError(null);
      try {
        const res = await refundService.listAdminRefunds(
          {
            pageSize: 20,
            cursor,
            search: filters.search.trim() || undefined,
            status: filters.status || undefined,
            merchantId: filters.merchantId || undefined,
            fromUtc: filters.fromUtc ? new Date(filters.fromUtc).toISOString() : undefined,
            toUtc: filters.toUtc ? new Date(filters.toUtc).toISOString() : undefined,
            sortBy: filters.sortBy,
            sortDirection: filters.sortDirection,
          },
          signal,
        );
        setAdminPage(res);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load refunds.');
        }
      } finally {
        setLoading(false);
      }
    },
    [canAccessAdmin],
  );

  useEffect(() => {
    if (!canAccessAdmin) return;
    const controller = new AbortController();
    void loadAdminRefunds(currentCursor, appliedFilters, controller.signal);
    return () => controller.abort();
  }, [canAccessAdmin, loadAdminRefunds, currentCursor, appliedFilters]);

  // Merchant-only load
  useEffect(() => {
    if (!canReadMerchantRefunds || !hasScope('payments:read')) return;
    const controller = new AbortController();
    paymentService
      .listPayments({ pageSize: 50 }, controller.signal)
      .then((res) => {
        const eligible = res.items.filter((p) =>
          ['Captured', 'PartiallyRefunded', 'Refunded'].includes(p.status),
        );
        setMerchantPayments(eligible);
        if (!selectedPaymentId && eligible.length > 0) {
          setSelectedPaymentId(eligible[0].publicId);
        }
      })
      .catch(() => {});
    return () => controller.abort();
  }, [canReadMerchantRefunds, hasScope, selectedPaymentId]);

  const loadMerchantPaymentRefunds = useCallback(
    async (paymentId: string, cursor: string | null, signal?: AbortSignal) => {
      if (!canReadMerchantRefunds || !paymentId.trim()) return;
      setLoading(true);
      setError(null);
      try {
        const res = await refundService.listPaymentRefunds(paymentId.trim(), 20, cursor, signal);
        setMerchantRefunds(res.items);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load refunds.');
          setMerchantRefunds([]);
        }
      } finally {
        setLoading(false);
      }
    },
    [canReadMerchantRefunds],
  );

  useEffect(() => {
    if (!canReadMerchantRefunds || !selectedPaymentId) return;
    const controller = new AbortController();
    void loadMerchantPaymentRefunds(selectedPaymentId, currentCursor, controller.signal);
    return () => controller.abort();
  }, [canReadMerchantRefunds, selectedPaymentId, currentCursor, loadMerchantPaymentRefunds]);

  // Inspect selected payment balance when Admin picks or types a Payment ID in Initiate Refund modal
  const inspectPaymentForRefund = async (paymentId: string) => {
    const trimmed = paymentId.trim();
    setTargetPaymentId(trimmed);
    setTargetPaymentDetail(null);
    setCreateError(null);
    if (!trimmed || !canAccessAdmin) return;

    setLoadingTargetPayment(true);
    try {
      const detail = await paymentService.getAdminPaymentDetails(trimmed);
      setTargetPaymentDetail(detail);
    } catch (err) {
      setCreateError(err instanceof Error ? err.message : 'Could not inspect payment balance.');
    } finally {
      setLoadingTargetPayment(false);
    }
  };

  const remainingRefundable = targetPaymentDetail
    ? Math.max(0, targetPaymentDetail.capturedAmount - targetPaymentDetail.refundedAmount)
    : null;

  const handlePrepareInitiate = (e: FormEvent) => {
    e.preventDefault();
    setCreateError(null);

    const pid = targetPaymentId.trim();
    if (!pid) {
      setCreateError('Select or enter a Payment Public ID.');
      return;
    }

    const parsedAmount = refundAmountInput.trim() ? Number(refundAmountInput.trim()) : null;
    if (parsedAmount !== null && (!Number.isInteger(parsedAmount) || parsedAmount <= 0)) {
      setCreateError('Refund amount must be a positive integer in minor units (or blank for full remaining balance).');
      return;
    }

    if (
      parsedAmount !== null &&
      remainingRefundable !== null &&
      parsedAmount > remainingRefundable
    ) {
      setCreateError(
        `Refund amount exceeds remaining refundable balance (${remainingRefundable} minor units).`,
      );
      return;
    }

    setConfirmSubmitOpen(true);
  };

  const executeRefundSubmission = async () => {
    const pid = targetPaymentId.trim();
    const parsedAmount = refundAmountInput.trim() ? Number(refundAmountInput.trim()) : null;

    setSubmitting(true);
    setCreateError(null);
    try {
      const payload = {
        amount: parsedAmount,
        reason: refundReasonInput.trim() || null,
        merchantReference: refundMerchantRefInput.trim() || null,
      };
      const created = isAdmin
        ? await refundService.createAdminRefund(pid, payload)
        : await refundService.createRefund(pid, payload);

      notify('success', 'Refund submitted', `Refund ${created.publicId} status: ${created.status}.`);
      setConfirmSubmitOpen(false);
      setCreateOpen(false);
      setRefundAmountInput('');
      setRefundReasonInput('');
      setRefundMerchantRefInput('');
      setTargetPaymentDetail(null);

      if (canAccessAdmin) {
        await loadAdminRefunds(currentCursor, appliedFilters);
      } else if (selectedPaymentId) {
        await loadMerchantPaymentRefunds(selectedPaymentId, currentCursor);
      }
    } catch (err) {
      const msg =
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Refund submission failed.';
      setCreateError(msg);
      setConfirmSubmitOpen(false);
    } finally {
      setSubmitting(false);
    }
  };

  const adminItems: AdminRefundSummaryDto[] = adminPage?.items ?? [];

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Refunds"
        subtitle={
          isAdmin
            ? 'Cross-merchant refund monitoring, detailed timelines, and authorized full or partial refund initiation.'
            : 'Inspect per-payment refund history and initiate eligible refunds.'
        }
        actions={
          <div className="row-actions">
            <button
              type="button"
              className="btn"
              onClick={() =>
                canAccessAdmin
                  ? void loadAdminRefunds(currentCursor, appliedFilters)
                  : void loadMerchantPaymentRefunds(selectedPaymentId, currentCursor)
              }
              disabled={loading}
            >
              <RefreshCw size={15} />
              <span>Refresh</span>
            </button>
            {canInitiateRefund && (
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => {
                  setCreateError(null);
                  setTargetPaymentId(isAdmin ? eligiblePayments[0]?.publicId ?? '' : selectedPaymentId);
                  setCreateOpen(true);
                  if (isAdmin && eligiblePayments[0]?.publicId) {
                    void inspectPaymentForRefund(eligiblePayments[0].publicId);
                  }
                }}
              >
                <Plus size={15} />
                <span>Initiate Refund</span>
              </button>
            )}
          </div>
        }
      />

      {canAccessAdmin && (
        <>
          <div className="kpi-grid">
            <Card title="Total Refunds (Matching)">
              <div className="metric-value">{adminPage?.totalMatchingCount ?? 0}</div>
              <div className="metric-caption">Across active filter selection</div>
            </Card>
            <Card title="Total Refund Volume (All Statuses)">
              <div className="metric-value mono" style={{ fontSize: '1.1rem' }}>
                {adminPage && adminPage.totalsByCurrency.length > 0
                  ? adminPage.totalsByCurrency
                      .map((t) => formatMinorUnits(t.totalAmountMinorUnits, t.currency))
                      .join(' · ')
                  : '0.00'}
              </div>
              <div className="metric-caption">Grouped by ISO 4217 currency</div>
            </Card>
            <Card title="Confirmed Succeeded Volume">
              <div className="metric-value mono" style={{ fontSize: '1.1rem', color: 'var(--success-text)' }}>
                {adminPage && adminPage.totalsByCurrency.length > 0
                  ? adminPage.totalsByCurrency
                      .map((t) => formatMinorUnits(t.succeededAmountMinorUnits, t.currency))
                      .join(' · ')
                  : '0.00'}
              </div>
              <div className="metric-caption">Only backend-confirmed Succeeded refunds</div>
            </Card>
          </div>

          <Card title="Search & Filter Refunds">
            <form
              className="toolbar"
              onSubmit={(e) => {
                e.preventDefault();
                setCursorHistory([null]);
                setCurrentCursor(null);
                setAppliedFilters({ ...draftFilters });
              }}
            >
              <input
                type="search"
                className="input-control"
                placeholder="Search refund ID, payment ID, reference, or merchant..."
                aria-label="Search refunds"
                value={draftFilters.search}
                onChange={(e) => setDraftFilters({ ...draftFilters, search: e.target.value })}
              />

              <select
                className="input-control"
                aria-label="Filter refunds by status"
                value={draftFilters.status}
                onChange={(e) => setDraftFilters({ ...draftFilters, status: e.target.value })}
              >
                <option value="">All statuses</option>
                <option value="Created">Created</option>
                <option value="Pending">Pending</option>
                <option value="Processing">Processing</option>
                <option value="Succeeded">Succeeded</option>
                <option value="Failed">Failed</option>
                <option value="Cancelled">Cancelled</option>
              </select>

              <select
                className="input-control"
                aria-label="Filter refunds by merchant"
                value={draftFilters.merchantId}
                onChange={(e) => setDraftFilters({ ...draftFilters, merchantId: e.target.value })}
              >
                <option value="">All merchants</option>
                {merchants.map((m) => (
                  <option key={m.publicId} value={m.publicId}>
                    {m.name} ({m.publicId})
                  </option>
                ))}
              </select>

              <input
                type="datetime-local"
                className="input-control"
                aria-label="Refunds from UTC"
                value={draftFilters.fromUtc}
                onChange={(e) => setDraftFilters({ ...draftFilters, fromUtc: e.target.value })}
              />

              <input
                type="datetime-local"
                className="input-control"
                aria-label="Refunds to UTC"
                value={draftFilters.toUtc}
                onChange={(e) => setDraftFilters({ ...draftFilters, toUtc: e.target.value })}
              />

              <button type="submit" className="btn btn-primary">
                Apply
              </button>
              <button
                type="button"
                className="btn"
                onClick={() => {
                  setDraftFilters(INITIAL_ADMIN_FILTERS);
                  setAppliedFilters(INITIAL_ADMIN_FILTERS);
                  setCursorHistory([null]);
                  setCurrentCursor(null);
                }}
              >
                Reset
              </button>
            </form>
          </Card>

          {error && (
            <ErrorBanner
              message={error}
              onRetry={() => void loadAdminRefunds(currentCursor, appliedFilters)}
            />
          )}

          <Card title="Refund Records">
            {loading ? (
              <div className="stack-form" aria-busy="true" aria-label="Loading refunds">
                {Array.from({ length: 4 }).map((_, idx) => (
                  <div key={idx} className="skeleton-card">
                    <div className="skeleton-line skeleton-medium" />
                    <div className="skeleton-line skeleton-short" />
                  </div>
                ))}
              </div>
            ) : adminItems.length === 0 ? (
              <EmptyState
                title="No refunds found"
                badgeText="0 refunds"
                description="No refund records match the active search, status, merchant, or date filters."
              />
            ) : (
              <>
                <DataTableShell
                  columns={[
                    'Refund ID',
                    'Payment ID',
                    'Merchant Name',
                    'Refund Amount',
                    'Currency',
                    'Status',
                    'Reason',
                    'Created (UTC)',
                    'Updated (UTC)',
                    'Actions',
                  ]}
                >
                  {adminItems.map((r) => (
                    <tr key={r.publicId}>
                      <td className="mono">{r.publicId}</td>
                      <td>
                        <Link to={`/admin/payments/${r.paymentPublicId}`} className="mono">
                          {r.paymentPublicId}
                        </Link>
                      </td>
                      <td>
                        <Link to={`/admin/merchants/${r.merchantPublicId}`}>{r.merchantName}</Link>
                      </td>
                      <td className="mono">{formatMinorUnits(r.amount, r.currency)}</td>
                      <td className="mono">{r.currency}</td>
                      <td>
                        <StatusBadge label={r.status} variant={getStatusBadgeVariant(r.status)} />
                      </td>
                      <td>{r.reason ?? '—'}</td>
                      <td>{formatUtcTimestamp(r.createdAtUtc)}</td>
                      <td>{formatUtcTimestamp(r.updatedAtUtc)}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-sm"
                          onClick={() => navigate(`/admin/refunds/${r.publicId}`)}
                        >
                          <Eye size={13} />
                          <span>Details</span>
                        </button>
                      </td>
                    </tr>
                  ))}
                </DataTableShell>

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
                    Page {cursorHistory.length} · Showing {adminItems.length} of{' '}
                    {adminPage?.totalMatchingCount ?? adminItems.length} refund(s)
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
              </>
            )}
          </Card>
        </>
      )}

      {/* Merchant-scoped view when authenticated strictly as Merchant */}
      {canReadMerchantRefunds && (
        <>
          <div className="two-col-grid">
            <Card title="Browse by Payment">
              <div className="toolbar">
                {merchantPayments.length > 0 && (
                  <select
                    className="input-control"
                    aria-label="Select refundable payment"
                    value={selectedPaymentId}
                    onChange={(e) => {
                      setSelectedPaymentId(e.target.value);
                      setCursorHistory([null]);
                      setCurrentCursor(null);
                    }}
                  >
                    <option value="">-- Choose payment --</option>
                    {merchantPayments.map((p) => (
                      <option key={p.publicId} value={p.publicId}>
                        {p.publicId} ({formatMinorUnits(p.capturedAmount, p.currency)} · {p.status})
                      </option>
                    ))}
                  </select>
                )}
                <input
                  type="text"
                  className="input-control mono"
                  placeholder="Enter Payment Public ID (pay_...)"
                  aria-label="Payment Public ID"
                  value={selectedPaymentId}
                  onChange={(e) => setSelectedPaymentId(e.target.value)}
                />
              </div>
            </Card>

            <Card title="Direct Refund Lookup">
              <form
                className="toolbar"
                onSubmit={(e) => {
                  e.preventDefault();
                  if (directRefundId.trim()) {
                    navigate(`/admin/refunds/${encodeURIComponent(directRefundId.trim())}`);
                  }
                }}
              >
                <input
                  type="text"
                  className="input-control mono"
                  placeholder="Enter Refund Public ID (ref_...)"
                  aria-label="Refund Public ID"
                  value={directRefundId}
                  onChange={(e) => setDirectRefundId(e.target.value)}
                />
                <button type="submit" className="btn btn-primary">
                  <Search size={14} />
                  Lookup
                </button>
              </form>
            </Card>
          </div>

          {error && (
            <ErrorBanner
              message={error}
              onRetry={() => void loadMerchantPaymentRefunds(selectedPaymentId, currentCursor)}
            />
          )}

          <Card
            title="Refund History"
            action={
              <select
                className="input-control"
                aria-label="Filter refunds by status"
                value={statusFilter}
                onChange={(e) => setStatusFilter(e.target.value)}
              >
                <option value="">All statuses</option>
                <option value="Pending">Pending</option>
                <option value="Processing">Processing</option>
                <option value="Succeeded">Succeeded</option>
                <option value="Failed">Failed</option>
              </select>
            }
          >
            {merchantRefunds.filter((r) => !statusFilter || r.status === statusFilter).length === 0 ? (
              <EmptyState
                title="No refunds found"
                badgeText="0 refunds"
                description="Select a payment with refunds to inspect."
              />
            ) : (
              <DataTableShell
                columns={['Refund ID', 'Payment ID', 'Merchant', 'Amount', 'Status', 'Created (UTC)', 'Actions']}
              >
                {merchantRefunds
                  .filter((r) => !statusFilter || r.status === statusFilter)
                  .map((r) => (
                    <tr key={r.publicId}>
                      <td className="mono">{r.publicId}</td>
                      <td className="mono">{r.paymentPublicId}</td>
                      <td>{merchantProfile?.name ?? 'Merchant'}</td>
                      <td className="mono">{formatMinorUnits(r.amount, r.currency)}</td>
                      <td>
                        <StatusBadge label={r.status} variant={getStatusBadgeVariant(r.status)} />
                      </td>
                      <td>{formatUtcTimestamp(r.createdAtUtc)}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-sm"
                          onClick={() => navigate(`/admin/refunds/${r.publicId}`)}
                        >
                          <Eye size={13} />
                          Details
                        </button>
                      </td>
                    </tr>
                  ))}
              </DataTableShell>
            )}
          </Card>
        </>
      )}

      {/* Initiate Refund Modal */}
      <Modal
        open={createOpen}
        title="Initiate Refund"
        onClose={() => !submitting && setCreateOpen(false)}
      >
        <form className="stack-form" onSubmit={handlePrepareInitiate}>
          {createError && <ErrorBanner title="Refund validation error" message={createError} />}

          {canAccessAdmin && eligiblePayments.length > 0 && (
            <label className="form-field">
              <span>Select Eligible Payment (Captured / Partially Refunded)</span>
              <select
                className="input-control"
                aria-label="Select payment to refund"
                value={targetPaymentId}
                onChange={(e) => void inspectPaymentForRefund(e.target.value)}
              >
                <option value="">-- Choose eligible payment --</option>
                {eligiblePayments.map((p) => (
                  <option key={p.publicId} value={p.publicId}>
                    {p.publicId} · {p.merchantName} · Remaining:{' '}
                    {formatMinorUnits(p.capturedAmount - p.refundedAmount, p.currency)}
                  </option>
                ))}
              </select>
            </label>
          )}

          <label className="form-field">
            <span>Payment Public ID</span>
            <input
              type="text"
              className="input-control mono"
              placeholder="pay_..."
              value={targetPaymentId}
              onChange={(e) => setTargetPaymentId(e.target.value)}
              onBlur={() => canAccessAdmin && void inspectPaymentForRefund(targetPaymentId)}
              required
            />
          </label>

          {loadingTargetPayment && <p className="text-muted">Checking remaining refundable balance...</p>}

          {targetPaymentDetail && (
            <div className="info-banner" style={{ marginBottom: 0 }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: '16px', fontSize: '0.86rem' }}>
                <div>
                  <strong>Original:</strong>{' '}
                  <span className="mono">
                    {formatMinorUnits(targetPaymentDetail.amount, targetPaymentDetail.currency)}
                  </span>
                </div>
                <div>
                  <strong>Already Refunded:</strong>{' '}
                  <span className="mono">
                    {formatMinorUnits(
                      targetPaymentDetail.refundedAmount,
                      targetPaymentDetail.currency,
                    )}
                  </span>
                </div>
                <div>
                  <strong>Remaining Refundable:</strong>{' '}
                  <span className="mono">
                    {formatMinorUnits(remainingRefundable ?? 0, targetPaymentDetail.currency)}
                  </span>
                </div>
              </div>
            </div>
          )}

          <label className="form-field">
            <span>Refund Amount in minor units (leave blank for full remaining balance)</span>
            <input
              type="number"
              min={1}
              step={1}
              className="input-control mono"
              placeholder="Partial minor units (optional)"
              value={refundAmountInput}
              onChange={(e) => setRefundAmountInput(e.target.value)}
            />
          </label>

          <label className="form-field">
            <span>Reason (optional)</span>
            <input
              type="text"
              className="input-control"
              placeholder="Customer returned order"
              value={refundReasonInput}
              onChange={(e) => setRefundReasonInput(e.target.value)}
            />
          </label>

          <label className="form-field">
            <span>Merchant Reference (optional)</span>
            <input
              type="text"
              className="input-control"
              placeholder="RMA-1001"
              value={refundMerchantRefInput}
              onChange={(e) => setRefundMerchantRefInput(e.target.value)}
            />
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
              Review &amp; Confirm Refund
            </button>
          </div>
        </form>
      </Modal>

      <ConfirmDialog
        open={confirmSubmitOpen}
        title="Confirm Refund Initiation"
        message={
          refundAmountInput.trim()
            ? `Submit refund of ${
                targetPaymentDetail
                  ? formatMinorUnits(Number(refundAmountInput), targetPaymentDetail.currency)
                  : `${refundAmountInput} minor units`
              } against payment ${targetPaymentId}?`
            : `Submit full remaining balance refund (${
                targetPaymentDetail && remainingRefundable !== null
                  ? formatMinorUnits(remainingRefundable, targetPaymentDetail.currency)
                  : 'full balance'
              }) against payment ${targetPaymentId}?`
        }
        confirmLabel="Confirm Refund"
        confirmDanger
        loading={submitting}
        onConfirm={() => void executeRefundSubmission()}
        onCancel={() => !submitting && setConfirmSubmitOpen(false)}
      />
    </div>
  );
}

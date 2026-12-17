import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import {
  Building2,
  Eye,
  Pencil,
  Plus,
  RefreshCw,
} from 'lucide-react';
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
import { MerchantForm } from '../../components/merchants/MerchantForm';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import type {
  CreateMerchantRequest,
  MerchantDto,
  MerchantSortField,
} from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

interface MerchantFilterState {
  search: string;
  status: string;
  fromDate: string;
  toDate: string;
  sortBy: MerchantSortField;
  sortDirection: 'asc' | 'desc';
}

export function MerchantsPage() {
  const { isAdmin } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();

  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const initialFilters: MerchantFilterState = {
    search: searchParams.get('search') ?? '',
    status: searchParams.get('status') ?? '',
    fromDate: '',
    toDate: '',
    sortBy: 'createdAtUtc',
    sortDirection: 'desc',
  };

  const [draftFilters, setDraftFilters] = useState<MerchantFilterState>(initialFilters);
  const [appliedFilters, setAppliedFilters] = useState<MerchantFilterState>(initialFilters);

  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [quickCreateOpen, setQuickCreateOpen] = useState(false);
  const [quickCreateError, setQuickCreateError] = useState<string | null>(null);
  const [toggleTarget, setToggleTarget] = useState<{
    merchant: MerchantDto;
    activate: boolean;
  } | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const currentCursor = cursorHistory[cursorHistory.length - 1] ?? null;

  const commitFilters = useCallback((next: MerchantFilterState) => {
    if (next.fromDate && next.toDate && next.fromDate > next.toDate) {
      setError('Registration "From" date cannot be later than "To" date.');
      return;
    }
    setError(null);
    setCursorHistory([null]);
    setAppliedFilters(next);
  }, []);

  const loadMerchants = useCallback(
    async (
      cursor: string | null,
      filters: MerchantFilterState,
      signal?: AbortSignal,
    ) => {
      if (!isAdmin) return;
      if (filters.fromDate && filters.toDate && filters.fromDate > filters.toDate) {
        setError('Registration "From" date cannot be later than "To" date.');
        return;
      }

      setLoading(true);
      setError(null);

      try {
        const res = await merchantService.listMerchants(
          {
            pageSize: 20,
            cursor,
            search: filters.search.trim() || undefined,
            status: filters.status || undefined,
            fromUtc: filters.fromDate ? `${filters.fromDate}T00:00:00.000Z` : undefined,
            toUtc: filters.toDate ? `${filters.toDate}T23:59:59.999Z` : undefined,
            sortBy: filters.sortBy,
            sortDirection: filters.sortDirection,
          },
          signal,
        );
        setMerchants(res.items);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load merchants.');
        }
      } finally {
        setLoading(false);
      }
    },
    [isAdmin],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadMerchants(currentCursor, appliedFilters, controller.signal);
    return () => controller.abort();
  }, [loadMerchants, currentCursor, appliedFilters]);

  const handleApplyFilters = (e: FormEvent) => {
    e.preventDefault();
    commitFilters(draftFilters);
  };

  const handleResetFilters = () => {
    const reset: MerchantFilterState = {
      search: '',
      status: '',
      fromDate: '',
      toDate: '',
      sortBy: 'createdAtUtc',
      sortDirection: 'desc',
    };
    setDraftFilters(reset);
    commitFilters(reset);
  };

  const handleQuickCreate = async (payload: CreateMerchantRequest) => {
    setSubmitting(true);
    setQuickCreateError(null);
    try {
      await merchantService.createMerchant(payload);
      notify('success', 'Merchant created', `${payload.name} provisioned.`);
      setQuickCreateOpen(false);
      await loadMerchants(currentCursor, appliedFilters);
    } catch (err) {
      const msg =
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Unable to create merchant.';
      setQuickCreateError(msg);
      notify('error', 'Merchant creation failed', msg);
    } finally {
      setSubmitting(false);
    }
  };

  const handleConfirmToggle = async () => {
    if (!toggleTarget) return;
    setSubmitting(true);
    try {
      if (toggleTarget.activate) {
        await merchantService.activateMerchant(toggleTarget.merchant.publicId);
        notify(
          'success',
          'Merchant activated',
          `${toggleTarget.merchant.name} is now Active.`,
        );
      } else {
        await merchantService.deactivateMerchant(toggleTarget.merchant.publicId);
        notify(
          'warning',
          'Merchant deactivated',
          `${toggleTarget.merchant.name} is now Suspended.`,
        );
      }
      setToggleTarget(null);
      await loadMerchants(currentCursor, appliedFilters);
    } catch (err) {
      notify(
        'error',
        'Status update failed',
        err instanceof Error ? err.message : 'Operation failed.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Merchants"
        subtitle="Manage merchant tenants, contact profiles, allowed ISO 4217 currencies, payment limits, and status."
        actions={
          <div className="row-actions">
            <button
              type="button"
              className="btn"
              onClick={() => void loadMerchants(currentCursor, appliedFilters)}
              disabled={loading}
            >
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
            <Link to="/admin/merchants/new" className="btn">
              <Plus size={15} />
              <span>Register Page</span>
            </Link>
            <button
              type="button"
              className="btn btn-primary"
              onClick={() => {
                setQuickCreateError(null);
                setQuickCreateOpen(true);
              }}
            >
              <Plus size={15} />
              <span>Create Merchant</span>
            </button>
          </div>
        }
      />

      {error && (
        <ErrorBanner
          message={error}
          onRetry={() => void loadMerchants(currentCursor, appliedFilters)}
        />
      )}

      <Card title="Search, Filter & Sort">
        <form className="toolbar" onSubmit={handleApplyFilters}>
          <input
            type="search"
            className="input-control"
            value={draftFilters.search}
            onChange={(e) =>
              setDraftFilters((prev) => ({ ...prev, search: e.target.value }))
            }
            placeholder="Search name, mrc_ ID, email, contact, or phone"
            aria-label="Filter merchants"
          />

          <select
            className="input-control"
            aria-label="Filter by merchant status"
            value={draftFilters.status}
            onChange={(e) => {
              const next = { ...draftFilters, status: e.target.value };
              setDraftFilters(next);
              commitFilters(next);
            }}
          >
            <option value="">All statuses</option>
            <option value="Pending">Pending</option>
            <option value="Active">Active</option>
            <option value="Suspended">Suspended</option>
            <option value="Closed">Closed</option>
          </select>

          <input
            type="date"
            className="input-control"
            aria-label="Registered from date"
            value={draftFilters.fromDate}
            onChange={(e) =>
              setDraftFilters((prev) => ({ ...prev, fromDate: e.target.value }))
            }
          />

          <input
            type="date"
            className="input-control"
            aria-label="Registered to date"
            value={draftFilters.toDate}
            onChange={(e) =>
              setDraftFilters((prev) => ({ ...prev, toDate: e.target.value }))
            }
          />

          <select
            className="input-control"
            aria-label="Sort merchants by"
            value={draftFilters.sortBy}
            onChange={(e) => {
              const next: MerchantFilterState = {
                ...draftFilters,
                sortBy: e.target.value as MerchantSortField,
              };
              setDraftFilters(next);
              commitFilters(next);
            }}
          >
            <option value="createdAtUtc">Sort: Registration Date</option>
            <option value="updatedAtUtc">Sort: Updated Date</option>
            <option value="name">Sort: Name</option>
            <option value="status">Sort: Status</option>
          </select>

          <select
            className="input-control"
            aria-label="Sort direction"
            value={draftFilters.sortDirection}
            onChange={(e) => {
              const next: MerchantFilterState = {
                ...draftFilters,
                sortDirection: e.target.value as 'asc' | 'desc',
              };
              setDraftFilters(next);
              commitFilters(next);
            }}
          >
            <option value="desc">Descending</option>
            <option value="asc">Ascending</option>
          </select>

          <button type="submit" className="btn btn-primary" disabled={loading}>
            Apply
          </button>
          <button
            type="button"
            className="btn"
            onClick={handleResetFilters}
            disabled={loading}
          >
            Reset
          </button>
        </form>
      </Card>

      <Card title="Registered Merchants">
        {loading ? (
          <div className="stack-form" aria-busy="true" aria-label="Loading merchants">
            {Array.from({ length: 4 }).map((_, i) => (
              <div key={i} className="skeleton-card">
                <div className="skeleton-line skeleton-medium" />
                <div className="skeleton-line skeleton-short" />
              </div>
            ))}
          </div>
        ) : merchants.length === 0 ? (
          <EmptyState
            icon={<Building2 size={20} />}
            title="No merchants match current criteria"
            description="Adjust search/status/date filters or register a new merchant tenant."
            badgeText="Merchants"
          />
        ) : (
          <DataTableShell
            columns={[
              'Merchant ID & Business Name',
              'Contact',
              'Status',
              'Currencies & Provider',
              'Max Limit',
              'Registration Date (UTC)',
              'Actions',
            ]}
          >
            {merchants.map((m) => (
              <tr key={m.publicId}>
                <td>
                  <div style={{ fontWeight: 600 }}>
                    <Link to={`/admin/merchants/${m.publicId}`}>{m.name}</Link>
                  </div>
                  <div className="mono text-muted">{m.publicId}</div>
                  {m.businessType && (
                    <div className="text-muted" style={{ fontSize: '0.78rem' }}>
                      {m.businessType}
                    </div>
                  )}
                </td>
                <td>
                  <div>{m.contactPerson || '—'}</div>
                  {m.email && (
                    <div className="text-muted" style={{ fontSize: '0.8rem' }}>
                      {m.email}
                    </div>
                  )}
                  {m.phone && (
                    <div className="mono text-muted" style={{ fontSize: '0.78rem' }}>
                      {m.phone}
                    </div>
                  )}
                </td>
                <td>
                  <StatusBadge label={m.status} variant={getStatusBadgeVariant(m.status)} />
                </td>
                <td>
                  <div className="mono">{m.allowedCurrencies.join(', ')}</div>
                  <div className="text-muted">Provider: {m.defaultProvider ?? 'mock'}</div>
                </td>
                <td className="mono">
                  {m.maxPaymentAmountMinorUnits
                    ? formatMinorUnits(
                        m.maxPaymentAmountMinorUnits,
                        m.allowedCurrencies[0] ?? 'USD',
                      )
                    : 'Unlimited'}
                </td>
                <td style={{ fontSize: '0.82rem', color: 'var(--text-secondary)' }}>
                  {formatUtcTimestamp(m.createdAtUtc)}
                </td>
                <td>
                  <div className="row-actions">
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => navigate(`/admin/merchants/${m.publicId}`)}
                    >
                      <Eye size={13} />
                      <span>Details</span>
                    </button>
                    {m.status !== 'Closed' && (
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => navigate(`/admin/merchants/${m.publicId}/edit`)}
                      >
                        <Pencil size={13} />
                        <span>Edit</span>
                      </button>
                    )}
                    {m.status === 'Active' ? (
                      <button
                        type="button"
                        className="btn btn-sm btn-danger"
                        onClick={() => setToggleTarget({ merchant: m, activate: false })}
                      >
                        Deactivate
                      </button>
                    ) : m.status === 'Suspended' ? (
                      <button
                        type="button"
                        className="btn btn-sm btn-primary"
                        onClick={() => setToggleTarget({ merchant: m, activate: true })}
                      >
                        Activate
                      </button>
                    ) : null}
                  </div>
                </td>
              </tr>
            ))}
          </DataTableShell>
        )}

        <div className="pagination-bar">
          <button
            type="button"
            className="btn btn-sm"
            disabled={cursorHistory.length <= 1 || loading}
            onClick={() => setCursorHistory((prev) => prev.slice(0, -1))}
          >
            Previous
          </button>
          <span className="text-muted">
            Page {cursorHistory.length} · Showing {merchants.length} on page
          </span>
          <button
            type="button"
            className="btn btn-sm"
            disabled={!hasMore || !nextCursor || loading}
            onClick={() => nextCursor && setCursorHistory((prev) => [...prev, nextCursor])}
          >
            Next
          </button>
        </div>
      </Card>

      <Modal
        open={quickCreateOpen}
        title="Create Merchant"
        onClose={() => !submitting && setQuickCreateOpen(false)}
      >
        <MerchantForm
          submitLabel="Create Merchant"
          submitting={submitting}
          apiError={quickCreateError}
          onSubmit={handleQuickCreate}
          onCancel={() => setQuickCreateOpen(false)}
        />
      </Modal>

      <ConfirmDialog
        open={toggleTarget !== null}
        title={toggleTarget?.activate ? 'Activate Merchant' : 'Deactivate Merchant'}
        message={
          toggleTarget?.activate
            ? `Activate '${toggleTarget.merchant.name}'? Its active API credentials will immediately resume access.`
            : `Deactivate (suspend) '${toggleTarget?.merchant.name}'? All API keys for this merchant will fail authentication while suspended.`
        }
        confirmLabel={toggleTarget?.activate ? 'Activate' : 'Deactivate'}
        confirmDanger={!toggleTarget?.activate}
        loading={submitting}
        onConfirm={() => void handleConfirmToggle()}
        onCancel={() => setToggleTarget(null)}
      />
    </div>
  );
}

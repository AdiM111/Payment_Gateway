import { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import {
  ArrowUpDown,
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
  MissingApiNotice,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { MerchantForm } from '../../components/merchants/MerchantForm';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import type { CreateMerchantRequest, MerchantDto } from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';
import {
  filterAndSortMerchants,
  type MerchantSortField,
  type SortDirection,
} from '../../utils/merchantValidation';

export function MerchantsPage() {
  const { isAdmin } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();

  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const [search, setSearch] = useState(searchParams.get('search') ?? '');
  const [statusFilter, setStatusFilter] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [sortField, setSortField] = useState<MerchantSortField>('createdAtUtc');
  const [sortDirection, setSortDirection] = useState<SortDirection>('desc');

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

  const loadMerchants = useCallback(
    async (cursor: string | null, signal?: AbortSignal) => {
      if (!isAdmin) return;
      setLoading(true);
      setError(null);

      try {
        const res = await merchantService.listMerchants(20, cursor, signal);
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
    void loadMerchants(currentCursor, controller.signal);
    return () => controller.abort();
  }, [loadMerchants, currentCursor]);

  const filteredAndSorted = useMemo(
    () =>
      filterAndSortMerchants(merchants, {
        search,
        status: statusFilter,
        fromDate,
        toDate,
        sortField,
        sortDirection,
      }),
    [merchants, search, statusFilter, fromDate, toDate, sortField, sortDirection],
  );

  const handleQuickCreate = async (payload: CreateMerchantRequest) => {
    setSubmitting(true);
    setQuickCreateError(null);
    try {
      await merchantService.createMerchant(payload);
      notify('success', 'Merchant created', `${payload.name} provisioned.`);
      setQuickCreateOpen(false);
      await loadMerchants(currentCursor);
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
      await loadMerchants(currentCursor);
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

  const toggleSort = (field: MerchantSortField) => {
    if (sortField === field) {
      setSortDirection((prev) => (prev === 'asc' ? 'desc' : 'asc'));
    } else {
      setSortField(field);
      setSortDirection('asc');
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Merchants"
        subtitle="Manage merchant tenants, allowed ISO 4217 currencies, payment limits, and activation status."
        actions={
          <div className="row-actions">
            <button
              type="button"
              className="btn"
              onClick={() => void loadMerchants(currentCursor)}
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

      <MissingApiNotice
        title="Backend DTO & server-side query scope"
        description="The backend Merchant entity stores PublicId, Name, Status, AllowedCurrencies, DefaultProvider, MaxPaymentAmountMinorUnits, AllowedReturnDomains, CreatedAtUtc, and UpdatedAtUtc (ContactPerson, Email, Phone, BusinessAddress, BusinessType are not present on MerchantDto). Server-side search/status/date query parameters are not implemented on GET /api/v1/admin/merchants, so filtering and sorting operate on the loaded cursor page."
        missingEndpoints={[
          'GET /api/v1/admin/merchants?search=&status=&fromUtc=&toUtc=',
          'GET /api/v1/admin/merchants/{id}/payments/summary',
        ]}
      />

      {error && (
        <ErrorBanner message={error} onRetry={() => void loadMerchants(currentCursor)} />
      )}

      <Card title="Search, Filter & Sort (Loaded Page)">
        <div className="toolbar">
          <input
            type="search"
            className="input-control"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search by business name or mrc_... ID"
            aria-label="Filter merchants"
          />

          <select
            className="input-control"
            aria-label="Filter by merchant status"
            value={statusFilter}
            onChange={(e) => setStatusFilter(e.target.value)}
          >
            <option value="">All statuses</option>
            <option value="Active">Active</option>
            <option value="Suspended">Suspended</option>
            <option value="Closed">Closed</option>
          </select>

          <input
            type="date"
            className="input-control"
            aria-label="Registered from date"
            value={fromDate}
            onChange={(e) => setFromDate(e.target.value)}
          />

          <input
            type="date"
            className="input-control"
            aria-label="Registered to date"
            value={toDate}
            onChange={(e) => setToDate(e.target.value)}
          />

          <button
            type="button"
            className="btn btn-sm"
            onClick={() => toggleSort('name')}
          >
            <ArrowUpDown size={13} />
            Sort Name ({sortField === 'name' ? sortDirection : '—'})
          </button>

          <button
            type="button"
            className="btn btn-sm"
            onClick={() => toggleSort('createdAtUtc')}
          >
            <ArrowUpDown size={13} />
            Sort Date ({sortField === 'createdAtUtc' ? sortDirection : '—'})
          </button>
        </div>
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
        ) : filteredAndSorted.length === 0 ? (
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
              'Status',
              'Currencies & Provider',
              'Max Limit',
              'Registration Date (UTC)',
              'Actions',
            ]}
          >
            {filteredAndSorted.map((m) => (
              <tr key={m.publicId}>
                <td>
                  <div style={{ fontWeight: 600 }}>
                    <Link to={`/admin/merchants/${m.publicId}`}>{m.name}</Link>
                  </div>
                  <div className="mono text-muted">{m.publicId}</div>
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
            Page {cursorHistory.length} · Showing {filteredAndSorted.length} of {merchants.length}{' '}
            on page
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

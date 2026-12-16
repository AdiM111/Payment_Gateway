import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { Eye, RefreshCw } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { paymentService } from '../../services/paymentService';
import { transactionService } from '../../services/transactionService';
import type { AdminTransactionDto, MerchantDto } from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

interface TransactionFilterState {
  search: string;
  merchantId: string;
  operation: string;
  status: string;
  minAmount: string;
  maxAmount: string;
  fromUtc: string;
  toUtc: string;
  sortDirection: 'asc' | 'desc';
}

const INITIAL_FILTERS: TransactionFilterState = {
  search: '',
  merchantId: '',
  operation: '',
  status: '',
  minAmount: '',
  maxAmount: '',
  fromUtc: '',
  toUtc: '',
  sortDirection: 'desc',
};

export function TransactionsPage() {
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();
  const canReadMerchant = isMerchant && hasScope('payments:read');
  const canAccess = isAdmin || canReadMerchant;

  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [rows, setRows] = useState<AdminTransactionDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [draftFilters, setDraftFilters] = useState<TransactionFilterState>(INITIAL_FILTERS);
  const [appliedFilters, setAppliedFilters] = useState<TransactionFilterState>(INITIAL_FILTERS);

  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const [selectedRow, setSelectedRow] = useState<AdminTransactionDto | null>(null);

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

  const loadTransactions = useCallback(
    async (cursor: string | null, filters: TransactionFilterState, signal?: AbortSignal) => {
      if (!canAccess) return;
      setLoading(true);
      setError(null);

      try {
        if (isAdmin) {
          const minAmount = filters.minAmount.trim() ? Number(filters.minAmount.trim()) : null;
          const maxAmount = filters.maxAmount.trim() ? Number(filters.maxAmount.trim()) : null;

          const res = await transactionService.listAdminTransactions(
            {
              pageSize: 25,
              cursor,
              search: filters.search.trim() || undefined,
              merchantId: filters.merchantId || undefined,
              operation: filters.operation || undefined,
              status: filters.status || undefined,
              minAmount: minAmount !== null && Number.isFinite(minAmount) ? minAmount : null,
              maxAmount: maxAmount !== null && Number.isFinite(maxAmount) ? maxAmount : null,
              fromUtc: filters.fromUtc ? new Date(filters.fromUtc).toISOString() : undefined,
              toUtc: filters.toUtc ? new Date(filters.toUtc).toISOString() : undefined,
              sortDirection: filters.sortDirection,
            },
            signal,
          );
          setRows(res.items);
          setNextCursor(res.nextCursor);
          setHasMore(res.hasMore);
        } else {
          const res = await paymentService.listPayments(
            { pageSize: 25, cursor },
            signal,
          );
          const flattened: AdminTransactionDto[] = [];
          const query = filters.search.trim().toLowerCase();

          for (const payment of res.items) {
            for (const attempt of payment.attempts ?? []) {
              if (filters.status && attempt.status.toLowerCase() !== filters.status.toLowerCase()) {
                continue;
              }
              if (filters.operation && attempt.operation.toLowerCase() !== filters.operation.toLowerCase()) {
                continue;
              }
              if (query) {
                const haystack = [
                  attempt.publicId,
                  payment.publicId,
                  payment.merchantReference ?? '',
                  attempt.providerReference ?? '',
                  attempt.operation,
                ]
                  .join(' ')
                  .toLowerCase();
                if (!haystack.includes(query)) continue;
              }
              flattened.push({
                transactionReference: attempt.publicId,
                attemptNumber: attempt.attemptNumber,
                paymentPublicId: payment.publicId,
                merchantReference: payment.merchantReference,
                merchantPublicId: merchantProfile?.merchantPublicId ?? '',
                merchantName: merchantProfile?.name ?? 'Authenticated Merchant',
                operation: attempt.operation,
                amount: payment.amount,
                currency: payment.currency,
                status: attempt.status,
                provider: attempt.provider,
                providerReference: attempt.providerReference,
                failureCode: attempt.failureCode,
                failureMessage: attempt.failureMessage,
                startedAtUtc: attempt.startedAtUtc,
                completedAtUtc: attempt.completedAtUtc,
              });
            }
          }

          flattened.sort(
            (a, b) =>
              new Date(b.startedAtUtc).getTime() - new Date(a.startedAtUtc).getTime(),
          );
          setRows(flattened);
          setNextCursor(res.nextCursor);
          setHasMore(res.hasMore);
        }
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load transactions.');
        }
      } finally {
        setLoading(false);
      }
    },
    [canAccess, isAdmin, merchantProfile],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadTransactions(currentCursor, appliedFilters, controller.signal);
    return () => controller.abort();
  }, [loadTransactions, currentCursor, appliedFilters]);

  const handleApplyFilters = (e: FormEvent) => {
    e.preventDefault();
    setCursorHistory([null]);
    setCurrentCursor(null);
    setAppliedFilters({ ...draftFilters });
  };

  const handleResetFilters = () => {
    setDraftFilters(INITIAL_FILTERS);
    setAppliedFilters(INITIAL_FILTERS);
    setCursorHistory([null]);
    setCurrentCursor(null);
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Transactions"
        subtitle="Provider execution attempts sourced from PaymentAttempt records (no duplicate transaction tables)."
        actions={
          canAccess ? (
            <button
              type="button"
              className="btn"
              onClick={() => void loadTransactions(currentCursor, appliedFilters)}
              disabled={loading}
            >
              <RefreshCw size={15} />
              <span>Refresh</span>
            </button>
          ) : undefined
        }
      />

      <Card title="Search & Filter Transactions">
        <form className="toolbar" onSubmit={handleApplyFilters}>
          <input
            type="search"
            className="input-control"
            placeholder="Search transaction ref, payment ID, reference..."
            aria-label="Search transaction attempts"
            value={draftFilters.search}
            onChange={(e) => setDraftFilters({ ...draftFilters, search: e.target.value })}
          />

          {isAdmin && (
            <select
              className="input-control"
              aria-label="Filter transactions by merchant"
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
          )}

          <select
            className="input-control"
            aria-label="Filter by operation"
            value={draftFilters.operation}
            onChange={(e) => setDraftFilters({ ...draftFilters, operation: e.target.value })}
          >
            <option value="">All operations</option>
            <option value="Create">Create</option>
            <option value="Authorize">Authorize</option>
            <option value="Capture">Capture</option>
            <option value="Cancel">Cancel</option>
            <option value="Refund">Refund</option>
            <option value="Reconcile">Reconcile</option>
          </select>

          <select
            className="input-control"
            aria-label="Filter by attempt status"
            value={draftFilters.status}
            onChange={(e) => setDraftFilters({ ...draftFilters, status: e.target.value })}
          >
            <option value="">All statuses</option>
            <option value="Initiated">Initiated</option>
            <option value="Succeeded">Succeeded</option>
            <option value="Failed">Failed</option>
            <option value="Unknown">Unknown</option>
          </select>

          {isAdmin && (
            <>
              <input
                type="datetime-local"
                className="input-control"
                aria-label="Transactions from UTC"
                value={draftFilters.fromUtc}
                onChange={(e) => setDraftFilters({ ...draftFilters, fromUtc: e.target.value })}
              />
              <input
                type="datetime-local"
                className="input-control"
                aria-label="Transactions to UTC"
                value={draftFilters.toUtc}
                onChange={(e) => setDraftFilters({ ...draftFilters, toUtc: e.target.value })}
              />
            </>
          )}

          <button type="submit" className="btn btn-primary">
            Apply
          </button>
          <button type="button" className="btn" onClick={handleResetFilters}>
            Reset
          </button>
        </form>
      </Card>

      {error && (
        <ErrorBanner
          message={error}
          onRetry={() => void loadTransactions(currentCursor, appliedFilters)}
        />
      )}

      <Card title={isAdmin ? 'Cross-Merchant Transaction Attempts' : 'Transaction Attempts'}>
        {loading ? (
          <div className="stack-form" aria-busy="true" aria-label="Loading transactions">
            {Array.from({ length: 4 }).map((_, idx) => (
              <div key={idx} className="skeleton-card">
                <div className="skeleton-line skeleton-medium" />
                <div className="skeleton-line skeleton-short" />
              </div>
            ))}
          </div>
        ) : rows.length === 0 ? (
          <EmptyState
            title="No transaction attempts found"
            badgeText="0 attempts"
            description="No provider attempts matched your active filters."
          />
        ) : (
          <>
            <DataTableShell
              columns={[
                'Transaction Ref',
                'Payment ID',
                'Merchant',
                'Operation',
                'Amount',
                'Currency',
                'Status',
                'Started (UTC)',
                'Actions',
              ]}
            >
              {rows.map((tx) => (
                <tr key={tx.transactionReference}>
                  <td className="mono">{tx.transactionReference}</td>
                  <td>
                    <Link to={`/admin/payments/${tx.paymentPublicId}`} className="mono">
                      {tx.paymentPublicId}
                    </Link>
                  </td>
                  <td>{tx.merchantName}</td>
                  <td>{tx.operation}</td>
                  <td className="mono">{formatMinorUnits(tx.amount, tx.currency)}</td>
                  <td className="mono">{tx.currency}</td>
                  <td>
                    <StatusBadge label={tx.status} variant={getStatusBadgeVariant(tx.status)} />
                  </td>
                  <td>{formatUtcTimestamp(tx.startedAtUtc)}</td>
                  <td>
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => setSelectedRow(tx)}
                    >
                      <Eye size={13} />
                      <span>Inspect</span>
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
                Page {cursorHistory.length} · {rows.length} transaction attempt(s)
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

      <Modal
        open={Boolean(selectedRow)}
        title={selectedRow ? `Transaction ${selectedRow.transactionReference}` : ''}
        onClose={() => setSelectedRow(null)}
      >
        {selectedRow && (
          <div className="stack-form">
            <div className="detail-grid">
              <div>
                <span className="text-muted">Transaction Ref</span>
                <div className="mono">{selectedRow.transactionReference}</div>
              </div>
              <div>
                <span className="text-muted">Payment ID</span>
                <div>
                  <Link to={`/admin/payments/${selectedRow.paymentPublicId}`} className="mono">
                    {selectedRow.paymentPublicId}
                  </Link>
                </div>
              </div>
              <div>
                <span className="text-muted">Merchant</span>
                <div>{selectedRow.merchantName}</div>
              </div>
              <div>
                <span className="text-muted">Merchant Reference</span>
                <div>{selectedRow.merchantReference ?? '—'}</div>
              </div>
              <div>
                <span className="text-muted">Attempt #</span>
                <div className="mono">{selectedRow.attemptNumber}</div>
              </div>
              <div>
                <span className="text-muted">Operation</span>
                <div>{selectedRow.operation}</div>
              </div>
              <div>
                <span className="text-muted">Amount</span>
                <div className="mono">
                  {formatMinorUnits(selectedRow.amount, selectedRow.currency)} ({selectedRow.currency})
                </div>
              </div>
              <div>
                <span className="text-muted">Status</span>
                <div>
                  <StatusBadge
                    label={selectedRow.status}
                    variant={getStatusBadgeVariant(selectedRow.status)}
                  />
                </div>
              </div>
              <div>
                <span className="text-muted">Provider</span>
                <div>{selectedRow.provider}</div>
              </div>
              <div>
                <span className="text-muted">Provider Reference</span>
                <div className="mono">{selectedRow.providerReference ?? '—'}</div>
              </div>
              <div>
                <span className="text-muted">Started (UTC)</span>
                <div>{formatUtcTimestamp(selectedRow.startedAtUtc)}</div>
              </div>
              <div>
                <span className="text-muted">Completed (UTC)</span>
                <div>{formatUtcTimestamp(selectedRow.completedAtUtc)}</div>
              </div>
            </div>

            {selectedRow.failureCode && (
              <ErrorBanner
                title={`Failure: ${selectedRow.failureCode}`}
                message={selectedRow.failureMessage ?? 'No details provided.'}
              />
            )}
          </div>
        )}
      </Modal>
    </div>
  );
}

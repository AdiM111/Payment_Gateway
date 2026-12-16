import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { Eye, GitCompareArrows, RefreshCw } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { monitoringService } from '../../services/monitoringService';
import type { AdminReconciliationDetailsDto, AdminReconciliationSummaryDto } from '../../types/system';
import { formatMinorUnits, formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';
import { MonitoringTabs } from './MonitoringTabs';

export function ReconciliationPage() {
  const [items, setItems] = useState<AdminReconciliationSummaryDto[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const [searchInput, setSearchInput] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [resultFilter, setResultFilter] = useState('');
  const [providerFilter, setProviderFilter] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const [pageIndex, setPageIndex] = useState(0);

  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [details, setDetails] = useState<AdminReconciliationDetailsDto | null>(null);
  const [detailsLoading, setDetailsLoading] = useState(false);

  const loadReconciliation = useCallback(
    async (signal?: AbortSignal) => {
      setLoading(true);
      setError(null);
      try {
        const res = await monitoringService.listReconciliations(
          {
            pageSize: 25,
            cursor,
            search: searchQuery || undefined,
            result: resultFilter || undefined,
            provider: providerFilter || undefined,
            fromUtc: fromDate ? new Date(fromDate).toISOString() : undefined,
            toUtc: toDate ? new Date(toDate).toISOString() : undefined,
            sortDirection: 'desc',
          },
          signal,
        );
        setItems(res.items);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load reconciliation status.');
        }
      } finally {
        setLoading(false);
      }
    },
    [cursor, searchQuery, resultFilter, providerFilter, fromDate, toDate],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadReconciliation(controller.signal);
    return () => controller.abort();
  }, [loadReconciliation]);

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setCursor(undefined);
    setPageIndex(0);
    setSearchQuery(searchInput.trim());
  };

  const handleInspect = async (id: string) => {
    setDetailsLoading(true);
    try {
      const dto = await monitoringService.getReconciliationDetails(id);
      setDetails(dto);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load reconciliation details.');
    } finally {
      setDetailsLoading(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Payment & Provider Reconciliation"
        subtitle="Read-only reconciliation diagnostics comparing internal payment/refund lifecycle against provider state. Status transitions are controlled exclusively by domain rules and ReconciliationWorker."
        actions={
          <button type="button" className="btn" onClick={() => void loadReconciliation()} disabled={loading}>
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
        }
      />

      <MonitoringTabs />

      {error && <ErrorBanner message={error} onRetry={() => void loadReconciliation()} />}

      <Card>
        <div className="toolbar" style={{ flexWrap: 'wrap', gap: '12px', alignItems: 'flex-end' }}>
          <form onSubmit={handleSearch} style={{ display: 'flex', gap: '8px', flex: '1 1 240px' }}>
            <div className="form-field" style={{ flex: 1 }}>
              <label htmlFor="rec-search">Search Reference / Merchant</label>
              <input
                id="rec-search"
                type="search"
                className="input-control"
                value={searchInput}
                onChange={(e) => setSearchInput(e.target.value)}
                placeholder="pay_..., ref_..., evt:..., or merchant"
              />
            </div>
            <button type="submit" className="btn" style={{ alignSelf: 'flex-end' }}>
              Search
            </button>
          </form>

          <div className="form-field" style={{ minWidth: '140px' }}>
            <label htmlFor="rec-provider-filter">Provider</label>
            <input
              id="rec-provider-filter"
              className="input-control"
              value={providerFilter}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setProviderFilter(e.target.value);
              }}
              placeholder="e.g. mock"
            />
          </div>

          <div className="form-field" style={{ minWidth: '150px' }}>
            <label htmlFor="rec-result-filter">Result</label>
            <select
              id="rec-result-filter"
              className="input-control"
              value={resultFilter}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setResultFilter(e.target.value);
              }}
            >
              <option value="">All Results</option>
              <option value="Pending">Pending</option>
              <option value="Mismatch">Mismatch</option>
              <option value="Reconciled">Reconciled</option>
              <option value="Failed">Failed</option>
            </select>
          </div>

          <div className="form-field">
            <label htmlFor="rec-from">From (UTC)</label>
            <input
              id="rec-from"
              type="datetime-local"
              className="input-control"
              value={fromDate}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setFromDate(e.target.value);
              }}
            />
          </div>

          <div className="form-field">
            <label htmlFor="rec-to">To (UTC)</label>
            <input
              id="rec-to"
              type="datetime-local"
              className="input-control"
              value={toDate}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setToDate(e.target.value);
              }}
            />
          </div>
        </div>

        {loading ? (
          <LoadingSpinner label="Evaluating reconciliation records..." />
        ) : items.length === 0 ? (
          <EmptyState
            icon={<GitCompareArrows size={20} />}
            title="No reconciliation items found"
            description="Pending processing operations, status mismatches, and worker-reconciled items appear here."
            badgeText="Clean"
          />
        ) : (
          <>
            <DataTableShell
              columns={[
                'Reconciliation ID',
                'Provider',
                'Merchant',
                'Payment Ref',
                'Internal Status',
                'Provider Status',
                'Result',
                'Difference / Mismatch',
                'Created (UTC)',
                'Details',
              ]}
            >
              {items.map((item) => (
                <tr key={item.reconciliationId}>
                  <td className="mono" style={{ fontSize: '0.78rem' }}>{item.reconciliationId}</td>
                  <td className="mono">{item.provider}</td>
                  <td>
                    {item.merchantName ? (
                      <>
                        <div style={{ fontWeight: 500 }}>{item.merchantName}</div>
                        <div className="mono" style={{ fontSize: '0.76rem', color: 'var(--text-muted)' }}>
                          {item.merchantPublicId}
                        </div>
                      </>
                    ) : (
                      <span style={{ color: 'var(--text-muted)' }}>Unlinked</span>
                    )}
                  </td>
                  <td className="mono" style={{ fontSize: '0.78rem' }}>
                    {item.paymentReference ? (
                      <Link to={`/admin/payments/${item.paymentReference}`} style={{ color: 'var(--brand-primary)' }}>
                        {item.paymentReference}
                      </Link>
                    ) : (
                      '—'
                    )}
                  </td>
                  <td>
                    <StatusBadge label={item.internalStatus} variant={getStatusBadgeVariant(item.internalStatus)} />
                  </td>
                  <td className="mono" style={{ fontSize: '0.78rem' }}>{item.providerStatus ?? 'Unavailable'}</td>
                  <td>
                    <StatusBadge label={item.reconciliationResult} variant={getStatusBadgeVariant(item.reconciliationResult)} />
                  </td>
                  <td style={{ fontSize: '0.78rem', maxWidth: '240px' }}>
                    {item.differenceSummary ?? (item.hasMismatch ? 'Mismatch detected' : 'Aligned')}
                  </td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(item.createdAtUtc)}</td>
                  <td>
                    <button
                      type="button"
                      className="btn btn-sm"
                      disabled={detailsLoading}
                      onClick={() => void handleInspect(item.reconciliationId)}
                    >
                      <Eye size={13} />
                      <span>Diagnostics</span>
                    </button>
                  </td>
                </tr>
              ))}
            </DataTableShell>

            {(pageIndex > 0 || hasMore) && (
              <div className="pagination-bar" style={{ marginTop: '14px', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <span style={{ fontSize: '0.84rem', color: 'var(--text-muted)' }}>
                  Page {pageIndex + 1} · {items.length} record(s)
                </span>
                <div style={{ display: 'flex', gap: '8px' }}>
                  {pageIndex > 0 && (
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => {
                        setCursor(undefined);
                        setPageIndex(0);
                      }}
                    >
                      First Page
                    </button>
                  )}
                  {hasMore && nextCursor && (
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => {
                        setCursor(nextCursor);
                        setPageIndex((p) => p + 1);
                      }}
                    >
                      Next Page
                    </button>
                  )}
                </div>
              </div>
            )}
          </>
        )}
      </Card>

      <Modal open={details !== null} title="Reconciliation Mismatch Diagnostics" onClose={() => setDetails(null)}>
        {details && (
          <div style={{ display: 'grid', gap: '10px', fontSize: '0.86rem' }}>
            <div><strong>Reconciliation ID:</strong> <span className="mono">{details.reconciliationId}</span> ({details.recordType})</div>
            <div><strong>Provider / Ref:</strong> {details.provider} · <span className="mono">{details.providerReference ?? 'Unavailable'}</span></div>
            {details.amountMinorUnits !== null && details.currency && (
              <div><strong>Amount:</strong> {formatMinorUnits(details.amountMinorUnits, details.currency)}</div>
            )}
            <div>
              <strong>Status Comparison:</strong> Internal <StatusBadge label={details.internalStatus} variant={getStatusBadgeVariant(details.internalStatus)} /> vs Provider{' '}
              <span className="mono">{details.providerStatus ?? 'Unavailable'}</span>
            </div>
            <div>
              <strong>Result:</strong> <StatusBadge label={details.reconciliationResult} variant={getStatusBadgeVariant(details.reconciliationResult)} />
            </div>
            <div><strong>Diagnostic Finding:</strong> {details.differenceSummary ?? 'None'}</div>
            <div><strong>Last Evaluated (UTC):</strong> {formatUtcTimestamp(details.lastEvaluatedAtUtc)}</div>

            <div>
              <strong>Recent Provider Attempts ({details.recentAttempts.length}):</strong>
              {details.recentAttempts.length === 0 ? (
                <div style={{ color: 'var(--text-muted)' }}>No attempt rows linked.</div>
              ) : (
                <ul style={{ margin: '4px 0 0', paddingLeft: '18px' }}>
                  {details.recentAttempts.map((a) => (
                    <li key={a.attemptNumber} className="mono" style={{ fontSize: '0.78rem' }}>
                      #{a.attemptNumber} {a.operation} → {a.status} {a.failureCode ? `(${a.failureCode})` : ''}
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </div>
        )}
      </Modal>
    </>
  );
}

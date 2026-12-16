import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { DatabaseZap, Eye, RefreshCw } from 'lucide-react';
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
import type { AdminOutboxDetailsDto, AdminOutboxSummaryDto } from '../../types/system';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';
import { MonitoringTabs } from './MonitoringTabs';

export function OutboxMonitoringPage() {
  const [items, setItems] = useState<AdminOutboxSummaryDto[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const [searchInput, setSearchInput] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const [pageIndex, setPageIndex] = useState(0);

  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [details, setDetails] = useState<AdminOutboxDetailsDto | null>(null);
  const [detailsLoading, setDetailsLoading] = useState(false);

  const loadOutbox = useCallback(
    async (signal?: AbortSignal) => {
      setLoading(true);
      setError(null);
      try {
        const res = await monitoringService.listOutboxMessages(
          {
            pageSize: 25,
            cursor,
            search: searchQuery || undefined,
            status: statusFilter || undefined,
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
          setError(err instanceof Error ? err.message : 'Unable to load outbox messages.');
        }
      } finally {
        setLoading(false);
      }
    },
    [cursor, searchQuery, statusFilter, fromDate, toDate],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadOutbox(controller.signal);
    return () => controller.abort();
  }, [loadOutbox]);

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setCursor(undefined);
    setPageIndex(0);
    setSearchQuery(searchInput.trim());
  };

  const handleInspect = async (id: string) => {
    setDetailsLoading(true);
    try {
      const dto = await monitoringService.getOutboxMessageDetails(id);
      setDetails(dto);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to inspect outbox message.');
    } finally {
      setDetailsLoading(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Transactional Outbox Monitoring"
        subtitle="Read-only inspection of outbox events, processing attempts, retry scheduling, and sanitized dispatch failures."
        actions={
          <button type="button" className="btn" onClick={() => void loadOutbox()} disabled={loading}>
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
        }
      />

      <MonitoringTabs />

      {error && <ErrorBanner message={error} onRetry={() => void loadOutbox()} />}

      <Card>
        <div className="toolbar" style={{ flexWrap: 'wrap', gap: '12px', alignItems: 'flex-end' }}>
          <form onSubmit={handleSearch} style={{ display: 'flex', gap: '8px', flex: '1 1 240px' }}>
            <div className="form-field" style={{ flex: 1 }}>
              <label htmlFor="outbox-search">Search Message / Aggregate / Event</label>
              <input
                id="outbox-search"
                type="search"
                className="input-control"
                value={searchInput}
                onChange={(e) => setSearchInput(e.target.value)}
                placeholder="Message GUID, event type, or correlation ID"
              />
            </div>
            <button type="submit" className="btn" style={{ alignSelf: 'flex-end' }}>
              Search
            </button>
          </form>

          <div className="form-field" style={{ minWidth: '150px' }}>
            <label htmlFor="outbox-status-filter">Processing Status</label>
            <select
              id="outbox-status-filter"
              className="input-control"
              value={statusFilter}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setStatusFilter(e.target.value);
              }}
            >
              <option value="">All Statuses</option>
              <option value="Pending">Pending</option>
              <option value="Processing">Processing</option>
              <option value="Processed">Processed</option>
              <option value="Failed">Failed</option>
            </select>
          </div>

          <div className="form-field">
            <label htmlFor="outbox-from">From (UTC)</label>
            <input
              id="outbox-from"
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
            <label htmlFor="outbox-to">To (UTC)</label>
            <input
              id="outbox-to"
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
          <LoadingSpinner label="Loading outbox backlog..." />
        ) : items.length === 0 ? (
          <EmptyState
            icon={<DatabaseZap size={20} />}
            title="No outbox messages found"
            description="Transactional outbox events created by payment and refund state changes appear here."
            badgeText="Outbox"
          />
        ) : (
          <>
            <DataTableShell
              columns={[
                'Message ID',
                'Event Type',
                'Aggregate ID',
                'Status',
                'Attempts',
                'Created (UTC)',
                'Processed (UTC)',
                'Next Retry (UTC)',
                'Details',
              ]}
            >
              {items.map((msg) => (
                <tr key={msg.id}>
                  <td className="mono" style={{ fontSize: '0.78rem' }}>{msg.id.slice(0, 8)}...</td>
                  <td>
                    <code className="mono code-pill">{msg.eventType}</code>
                  </td>
                  <td className="mono" style={{ fontSize: '0.78rem' }}>
                    {msg.aggregateType} · {msg.aggregateId.slice(0, 8)}...
                  </td>
                  <td>
                    <StatusBadge label={msg.status} variant={getStatusBadgeVariant(msg.status)} />
                  </td>
                  <td className="mono">{msg.retryCount}</td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(msg.createdAtUtc)}</td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(msg.processedAtUtc)}</td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(msg.nextAttemptAtUtc)}</td>
                  <td>
                    <button
                      type="button"
                      className="btn btn-sm"
                      disabled={detailsLoading}
                      onClick={() => void handleInspect(msg.id)}
                    >
                      <Eye size={13} />
                      <span>Details</span>
                    </button>
                  </td>
                </tr>
              ))}
            </DataTableShell>

            {(pageIndex > 0 || hasMore) && (
              <div className="pagination-bar" style={{ marginTop: '14px', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <span style={{ fontSize: '0.84rem', color: 'var(--text-muted)' }}>
                  Page {pageIndex + 1} · {items.length} message(s)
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

      <Modal open={details !== null} title="Outbox Message Diagnostics" onClose={() => setDetails(null)}>
        {details && (
          <div style={{ display: 'grid', gap: '10px', fontSize: '0.86rem' }}>
            <div><strong>Message ID:</strong> <span className="mono">{details.id}</span></div>
            <div><strong>Aggregate:</strong> {details.aggregateType} (<span className="mono">{details.aggregateId}</span>)</div>
            <div><strong>Event Type:</strong> <code className="mono code-pill">{details.eventType}</code></div>
            <div><strong>Status:</strong> <StatusBadge label={details.status} variant={getStatusBadgeVariant(details.status)} /> (Retries: {details.retryCount})</div>
            <div><strong>Created:</strong> {formatUtcTimestamp(details.createdAtUtc)}</div>
            <div><strong>Processed:</strong> {formatUtcTimestamp(details.processedAtUtc)}</div>
            <div><strong>Next Retry:</strong> {formatUtcTimestamp(details.nextAttemptAtUtc)}</div>
            {details.errorSummary && (
              <div>
                <strong>Sanitized Failure Diagnostic:</strong>
                <div style={{ color: 'var(--color-danger)', marginTop: '4px' }}>{details.errorSummary}</div>
              </div>
            )}
            <div>
              <strong>Sanitized Payload Summary:</strong>
              <pre className="mono" style={{ marginTop: '4px', padding: '8px', background: 'var(--surface-subtle)', borderRadius: '6px', whiteSpace: 'pre-wrap' }}>
                {details.sanitizedPayloadSummary ?? 'Unavailable'}
              </pre>
            </div>
            <div>
              <strong>Linked Webhook Deliveries ({details.deliveries.length}):</strong>
              {details.deliveries.length === 0 ? (
                <div style={{ color: 'var(--text-muted)' }}>No endpoint deliveries spawned yet.</div>
              ) : (
                <ul style={{ margin: '4px 0 0', paddingLeft: '18px' }}>
                  {details.deliveries.map((d) => (
                    <li key={d.deliveryId} className="mono" style={{ fontSize: '0.78rem' }}>
                      {d.endpointPublicId} · {d.status} (HTTP {d.lastResponseStatusCode ?? '—'}, Attempts: {d.attemptCount})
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

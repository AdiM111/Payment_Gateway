import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Eye, RefreshCw, ScrollText } from 'lucide-react';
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
import type { AdminAuditLogDetailsDto, AdminAuditLogSummaryDto } from '../../types/system';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';
import { MonitoringTabs } from './MonitoringTabs';

export function AuditLogsPage() {
  const [items, setItems] = useState<AdminAuditLogSummaryDto[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const [searchInput, setSearchInput] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [actorType, setActorType] = useState('');
  const [actionFilter, setActionFilter] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const [pageIndex, setPageIndex] = useState(0);

  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [selectedDetails, setSelectedDetails] = useState<AdminAuditLogDetailsDto | null>(null);
  const [detailsLoading, setDetailsLoading] = useState(false);

  const loadAuditLogs = useCallback(
    async (signal?: AbortSignal) => {
      setLoading(true);
      setError(null);
      try {
        const res = await monitoringService.listAuditLogs(
          {
            pageSize: 25,
            cursor,
            search: searchQuery || undefined,
            actorType: actorType || undefined,
            action: actionFilter || undefined,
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
          setError(err instanceof Error ? err.message : 'Unable to load audit logs.');
        }
      } finally {
        setLoading(false);
      }
    },
    [cursor, searchQuery, actorType, actionFilter, fromDate, toDate],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadAuditLogs(controller.signal);
    return () => controller.abort();
  }, [loadAuditLogs]);

  const handleOpenDetails = async (id: string) => {
    setDetailsLoading(true);
    try {
      const detail = await monitoringService.getAuditLogDetails(id);
      setSelectedDetails(detail);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load audit log details.');
    } finally {
      setDetailsLoading(false);
    }
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setCursor(undefined);
    setPageIndex(0);
    setSearchQuery(searchInput.trim());
  };

  return (
    <>
      <PageHeader
        title="Security & Operational Audit Logs"
        subtitle="Immutable cross-merchant audit events with sanitized diagnostics. Passwords, raw API keys, and signing secrets are never exposed."
        actions={
          <button type="button" className="btn" onClick={() => void loadAuditLogs()} disabled={loading}>
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
        }
      />

      <MonitoringTabs />

      {error && <ErrorBanner message={error} onRetry={() => void loadAuditLogs()} />}

      <Card>
        <div className="toolbar" style={{ flexWrap: 'wrap', gap: '12px', alignItems: 'flex-end' }}>
          <form onSubmit={handleSearch} style={{ display: 'flex', gap: '8px', flex: '1 1 240px' }}>
            <div className="form-field" style={{ flex: 1 }}>
              <label htmlFor="audit-search">Search Actor / Entity / Correlation</label>
              <input
                id="audit-search"
                type="search"
                className="input-control"
                value={searchInput}
                onChange={(e) => setSearchInput(e.target.value)}
                placeholder="admin:..., pay_..., key_..., mrc_..."
              />
            </div>
            <button type="submit" className="btn" style={{ alignSelf: 'flex-end' }}>
              Search
            </button>
          </form>

          <div className="form-field" style={{ minWidth: '150px' }}>
            <label htmlFor="audit-actor-type">Actor Type</label>
            <select
              id="audit-actor-type"
              className="input-control"
              value={actorType}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setActorType(e.target.value);
              }}
            >
              <option value="">All Actors</option>
              <option value="Admin">Admin</option>
              <option value="Merchant">Merchant</option>
              <option value="Worker">Worker</option>
              <option value="ProviderWebhook">ProviderWebhook</option>
              <option value="System">System</option>
            </select>
          </div>

          <div className="form-field" style={{ minWidth: '170px' }}>
            <label htmlFor="audit-action-filter">Action</label>
            <input
              id="audit-action-filter"
              className="input-control"
              value={actionFilter}
              onChange={(e) => {
                setCursor(undefined);
                setPageIndex(0);
                setActionFilter(e.target.value);
              }}
              placeholder="e.g. credential., payment."
            />
          </div>

          <div className="form-field">
            <label htmlFor="audit-from">From (UTC)</label>
            <input
              id="audit-from"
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
            <label htmlFor="audit-to">To (UTC)</label>
            <input
              id="audit-to"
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
          <LoadingSpinner label="Loading audit logs..." />
        ) : items.length === 0 ? (
          <EmptyState
            icon={<ScrollText size={20} />}
            title="No audit logs matched"
            description="Adjust filters or search terms to view security and operational audit records."
            badgeText="Audit"
          />
        ) : (
          <>
            <DataTableShell
              columns={[
                'Audit ID',
                'Actor',
                'Actor Type',
                'Action',
                'Entity',
                'Result',
                'Timestamp (UTC)',
                'Details',
              ]}
            >
              {items.map((item) => (
                <tr key={item.id}>
                  <td className="mono" style={{ fontSize: '0.78rem' }}>{item.id.slice(0, 8)}...</td>
                  <td className="mono" style={{ fontSize: '0.8rem' }}>{item.actor}</td>
                  <td>
                    <StatusBadge label={item.actorType} variant="neutral" />
                  </td>
                  <td className="mono" style={{ fontSize: '0.8rem' }}>{item.action}</td>
                  <td>
                    <div style={{ fontWeight: 500 }}>{item.resourceType}</div>
                    <div className="mono" style={{ fontSize: '0.76rem', color: 'var(--text-muted)' }}>
                      {item.resourceId}
                    </div>
                  </td>
                  <td>
                    <StatusBadge
                      label={item.outcome}
                      variant={getStatusBadgeVariant(item.outcome === 'success' ? 'Active' : item.outcome)}
                    />
                  </td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(item.timestampUtc)}</td>
                  <td>
                    <button
                      type="button"
                      className="btn btn-sm"
                      disabled={detailsLoading}
                      onClick={() => void handleOpenDetails(item.id)}
                    >
                      <Eye size={13} />
                      <span>Inspect</span>
                    </button>
                  </td>
                </tr>
              ))}
            </DataTableShell>

            {(pageIndex > 0 || hasMore) && (
              <div className="pagination-bar" style={{ marginTop: '14px', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <span style={{ fontSize: '0.84rem', color: 'var(--text-muted)' }}>
                  Page {pageIndex + 1} · {items.length} entry(s)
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

      <Modal
        open={selectedDetails !== null}
        title="Audit Event Details"
        onClose={() => setSelectedDetails(null)}
      >
        {selectedDetails && (
          <div style={{ display: 'grid', gap: '10px', fontSize: '0.88rem' }}>
            <div><strong>Audit ID:</strong> <span className="mono">{selectedDetails.id}</span></div>
            <div><strong>Actor:</strong> <span className="mono">{selectedDetails.actor}</span> ({selectedDetails.actorType})</div>
            <div><strong>Action:</strong> <span className="mono">{selectedDetails.action}</span></div>
            <div><strong>Entity:</strong> {selectedDetails.resourceType} · <span className="mono">{selectedDetails.resourceId}</span></div>
            <div><strong>Merchant:</strong> {selectedDetails.merchantName ? `${selectedDetails.merchantName} (${selectedDetails.merchantPublicId})` : 'Platform / Cross-Merchant'}</div>
            <div><strong>Outcome:</strong> <StatusBadge label={selectedDetails.outcome} variant={getStatusBadgeVariant(selectedDetails.outcome === 'success' ? 'Active' : selectedDetails.outcome)} /></div>
            <div><strong>Correlation ID:</strong> <span className="mono">{selectedDetails.correlationId ?? '—'}</span></div>
            <div><strong>Timestamp (UTC):</strong> {formatUtcTimestamp(selectedDetails.timestampUtc)}</div>
            <div>
              <strong>Sanitized Metadata:</strong>
              <pre className="mono" style={{ marginTop: '6px', padding: '10px', background: 'var(--surface-subtle)', borderRadius: '6px', whiteSpace: 'pre-wrap' }}>
                {selectedDetails.detailsSummary ?? 'No additional sanitized metadata.'}
              </pre>
            </div>
          </div>
        )}
      </Modal>
    </>
  );
}

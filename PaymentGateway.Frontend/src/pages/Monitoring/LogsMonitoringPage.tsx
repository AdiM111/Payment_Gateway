import { useCallback, useEffect, useMemo, useState } from 'react';
import { RefreshCw } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  MissingApiNotice,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useApiHealth } from '../../hooks/useApiHealth';
import { webhookService } from '../../services/webhookService';
import type { WebhookDeliveryDto } from '../../types/gateway';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';
import { SystemMonitoringPage } from './SystemMonitoringPage';

export function LogsMonitoringPage() {
  const { isAdmin, isMerchant, hasScope } = useAuth();
  if (isAdmin) {
    return <SystemMonitoringPage />;
  }
  const {
    loading: healthLoading,
    error: healthError,
    liveness,
    readiness,
    systemInfo,
    refresh: refreshHealth,
  } = useApiHealth();

  const canReadDeliveries = isMerchant && hasScope('webhooks:read');
  const [deliveries, setDeliveries] = useState<WebhookDeliveryDto[]>([]);
  const [deliveriesLoading, setDeliveriesLoading] = useState(false);
  const [deliveriesError, setDeliveriesError] = useState<string | null>(null);
  const [statusFilter, setStatusFilter] = useState('failures');
  const [fromUtc, setFromUtc] = useState('');
  const [toUtc, setToUtc] = useState('');

  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  const loadDeliveries = useCallback(
    async (cursor: string | null, signal?: AbortSignal) => {
      if (!canReadDeliveries) return;
      setDeliveriesLoading(true);
      setDeliveriesError(null);
      try {
        const res = await webhookService.listDeliveries(25, cursor, signal);
        setDeliveries(res.items);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if ((err as { name?: string }).name === 'CanceledError') return;
        setDeliveriesError(
          err instanceof Error ? err.message : 'Failed to load webhook delivery logs.',
        );
      } finally {
        setDeliveriesLoading(false);
      }
    },
    [canReadDeliveries],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDeliveries(currentCursor, controller.signal);
    return () => controller.abort();
  }, [loadDeliveries, currentCursor]);

  const filteredDeliveries = useMemo(() => {
    return deliveries.filter((d) => {
      const normalized = d.status.toLowerCase();
      if (statusFilter === 'failures') {
        if (!['failed', 'retrying', 'deadlettered'].includes(normalized) && !d.lastError) {
          return false;
        }
      } else if (statusFilter !== 'all' && normalized !== statusFilter.toLowerCase()) {
        return false;
      }

      const createdMs = new Date(d.createdAtUtc).getTime();
      if (fromUtc && createdMs < new Date(fromUtc).getTime()) return false;
      if (toUtc && createdMs > new Date(toUtc).getTime()) return false;
      return true;
    });
  }, [deliveries, statusFilter, fromUtc, toUtc]);

  const readinessChecks = readiness?.checks ?? [];

  return (
    <div>
      <PageHeader
        title="Logs & Monitoring"
        subtitle="Real-time API readiness, SQL Server dependency checks, and webhook delivery telemetry."
        actions={
          <button
            type="button"
            className="btn"
            onClick={() => {
              void refreshHealth();
              if (canReadDeliveries) void loadDeliveries(currentCursor);
            }}
          >
            <RefreshCw size={15} />
            Refresh All
          </button>
        }
      />

      <MissingApiNotice
        title="Cross-merchant monitoring views require Admin authentication"
        description="Live health checks (/health/live, /health/ready, /api/v1/system/info) and your merchant webhook delivery logs are connected below. Application audit logs, transactional outbox queues, reconciliation diagnostics, and worker heartbeats require signing in with an Admin key."
        missingEndpoints={[
          'GET /api/v1/admin/audit-logs',
          'GET /api/v1/admin/outbox',
          'GET /api/v1/admin/reconciliation',
          'GET /api/v1/admin/workers/health',
        ]}
      />

      {healthError && <ErrorBanner message={healthError} onRetry={() => void refreshHealth()} />}

      <div className="card-grid" style={{ marginBottom: '20px' }}>
        <article className="metric-card">
          <div className="metric-label">API Liveness (/health/live)</div>
          <div className="metric-value" style={{ fontSize: '1.25rem' }}>
            {healthLoading ? 'Checking...' : liveness?.status ?? 'Unavailable'}
          </div>
          <div className="metric-meta">
            <StatusBadge
              label={liveness?.status ?? 'Unknown'}
              variant={getStatusBadgeVariant(liveness?.status ?? 'Unknown')}
            />
          </div>
        </article>

        <article className="metric-card">
          <div className="metric-label">API Readiness (/health/ready)</div>
          <div className="metric-value" style={{ fontSize: '1.25rem' }}>
            {healthLoading ? 'Checking...' : readiness?.status ?? 'Unavailable'}
          </div>
          <div className="metric-meta">
            <StatusBadge
              label={readiness?.status ?? 'Unknown'}
              variant={getStatusBadgeVariant(readiness?.status ?? 'Unknown')}
            />
          </div>
        </article>

        <article className="metric-card">
          <div className="metric-label">Service Runtime</div>
          <div className="metric-value" style={{ fontSize: '1.15rem' }}>
            {systemInfo?.service ?? 'PaymentGateway.API'}
          </div>
          <div className="metric-meta">
            {systemInfo
              ? `${systemInfo.environment} · ${systemInfo.phase}`
              : 'Metadata unavailable'}
          </div>
        </article>
      </div>

      <Card title="Health Dependency Checks">
        {healthLoading ? (
          <LoadingSpinner label="Probing readiness dependencies..." />
        ) : readinessChecks.length === 0 ? (
          <EmptyState
            title="No dependency entries reported"
            badgeText="Unavailable"
            description="Check API connectivity or CORS settings to inspect SQL Server readiness."
          />
        ) : (
          <DataTableShell columns={['Dependency', 'Status', 'Duration (ms)', 'Description']}>
            {readinessChecks.map((entry) => (
              <tr key={entry.name}>
                <td className="mono">{entry.name}</td>
                <td>
                  <StatusBadge
                    label={entry.status}
                    variant={getStatusBadgeVariant(entry.status)}
                  />
                </td>
                <td className="mono">{entry.durationMs.toFixed(1)} ms</td>
                <td>{entry.description ?? 'Operational'}</td>
              </tr>
            ))}
          </DataTableShell>
        )}
      </Card>

      <div style={{ marginTop: '20px' }}>
        <Card
          title="Merchant Webhook Delivery Logs & Failures"
          action={
            canReadDeliveries ? (
              <div className="row-actions">
                <select
                  className="input-control"
                  aria-label="Filter delivery log status"
                  value={statusFilter}
                  onChange={(e) => setStatusFilter(e.target.value)}
                >
                  <option value="failures">Failures &amp; Retrying Only</option>
                  <option value="all">All Deliveries</option>
                  <option value="Delivered">Delivered</option>
                  <option value="Retrying">Retrying</option>
                  <option value="DeadLettered">DeadLettered</option>
                  <option value="Pending">Pending</option>
                </select>
                <input
                  type="datetime-local"
                  className="input-control"
                  aria-label="Filter from date"
                  value={fromUtc}
                  onChange={(e) => setFromUtc(e.target.value)}
                />
                <input
                  type="datetime-local"
                  className="input-control"
                  aria-label="Filter to date"
                  value={toUtc}
                  onChange={(e) => setToUtc(e.target.value)}
                />
              </div>
            ) : undefined
          }
        >
          {!isMerchant ? (
            <EmptyState
              title="Merchant session required"
              badgeText="Auth scoped"
              description="Sign in with a merchant API credential having 'webhooks:read' to inspect webhook delivery failures."
            />
          ) : !canReadDeliveries ? (
            <ErrorBanner
              title="Insufficient permissions"
              message="Current merchant credential lacks 'webhooks:read'."
            />
          ) : deliveriesError ? (
            <ErrorBanner
              message={deliveriesError}
              onRetry={() => void loadDeliveries(currentCursor)}
            />
          ) : deliveriesLoading ? (
            <LoadingSpinner label="Loading delivery logs..." />
          ) : filteredDeliveries.length === 0 ? (
            <EmptyState
              title="No matching delivery logs"
              badgeText="Clean"
              description="No webhook delivery failures or matching events found on this page."
            />
          ) : (
            <>
              <DataTableShell
                columns={[
                  'Delivery ID',
                  'Event Type',
                  'Status',
                  'HTTP Code',
                  'Response Class',
                  'Error Summary',
                  'Next Retry (UTC)',
                  'Created (UTC)',
                ]}
              >
                {filteredDeliveries.map((d) => (
                  <tr key={d.deliveryId}>
                    <td className="mono">{d.deliveryId}</td>
                    <td>
                      <code className="mono code-pill">{d.eventType}</code>
                    </td>
                    <td>
                      <StatusBadge label={d.status} variant={getStatusBadgeVariant(d.status)} />
                    </td>
                    <td className="mono">{d.lastResponseStatusCode ?? '—'}</td>
                    <td>{d.responseClass ?? '—'}</td>
                    <td>{d.lastError ?? '—'}</td>
                    <td>{formatUtcTimestamp(d.nextAttemptAtUtc)}</td>
                    <td>{formatUtcTimestamp(d.createdAtUtc)}</td>
                  </tr>
                ))}
              </DataTableShell>

              <div className="pagination-bar">
                <span className="text-muted">
                  Page {cursorHistory.length} · {filteredDeliveries.length} matching row(s)
                </span>
                <div className="row-actions">
                  <button
                    type="button"
                    className="btn btn-sm"
                    disabled={cursorHistory.length <= 1 || deliveriesLoading}
                    onClick={() => {
                      const updated = cursorHistory.slice(0, -1);
                      setCursorHistory(updated);
                      setCurrentCursor(updated[updated.length - 1] ?? null);
                    }}
                  >
                    Previous
                  </button>
                  <button
                    type="button"
                    className="btn btn-sm"
                    disabled={!hasMore || !nextCursor || deliveriesLoading}
                    onClick={() => {
                      if (!nextCursor) return;
                      setCursorHistory((prev) => [...prev, nextCursor]);
                      setCurrentCursor(nextCursor);
                    }}
                  >
                    Next
                  </button>
                </div>
              </div>
            </>
          )}
        </Card>
      </div>
    </div>
  );
}

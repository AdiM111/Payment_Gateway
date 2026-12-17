import { useCallback, useEffect, useState } from 'react';
import { RefreshCw, Trash2 } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useApiHealth } from '../../hooks/useApiHealth';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { monitoringService } from '../../services/monitoringService';
import type {
  AdminApplicationLogEntryDto,
  AdminObservabilitySummaryDto,
  AdminWorkersHealthResponseDto,
} from '../../types/system';
import { errorMonitor, type ClientErrorRecord } from '../../utils/errorMonitor';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';
import { MonitoringTabs } from './MonitoringTabs';

export function SystemMonitoringPage() {
  const { isAdmin } = useAuth();
  const {
    loading: healthLoading,
    error: healthError,
    liveness,
    readiness,
    systemInfo,
    refresh: refreshHealth,
  } = useApiHealth();

  const [workersHealth, setWorkersHealth] = useState<AdminWorkersHealthResponseDto | null>(null);
  const [workersLoading, setWorkersLoading] = useState(false);
  const [workersError, setWorkersError] = useState<string | null>(null);

  const [observability, setObservability] = useState<AdminObservabilitySummaryDto | null>(null);
  const [obsLoading, setObsLoading] = useState(false);
  const [obsError, setObsError] = useState<string | null>(null);

  // Paginated sanitized application logs state
  const [logs, setLogs] = useState<AdminApplicationLogEntryDto[]>([]);
  const [logsLoading, setLogsLoading] = useState(false);
  const [logsError, setLogsError] = useState<string | null>(null);
  const [levelFilter, setLevelFilter] = useState('');
  const [correlationSearch, setCorrelationSearch] = useState('');
  const [textSearch, setTextSearch] = useState('');
  const [fromUtc, setFromUtc] = useState('');
  const [toUtc, setToUtc] = useState('');
  const [appliedFilters, setAppliedFilters] = useState({
    level: '',
    correlationId: '',
    search: '',
    fromUtc: '',
    toUtc: '',
  });
  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMoreLogs, setHasMoreLogs] = useState(false);

  const [clientErrors, setClientErrors] = useState<ClientErrorRecord[]>(() =>
    errorMonitor.getRecordedErrors(),
  );

  useEffect(() => {
    return errorMonitor.subscribe(() => {
      setClientErrors(errorMonitor.getRecordedErrors());
    });
  }, []);

  const loadWorkersHealth = useCallback(
    async (signal?: AbortSignal) => {
      if (!isAdmin) return;
      setWorkersLoading(true);
      setWorkersError(null);
      try {
        const data = await monitoringService.getWorkersHealth(signal);
        setWorkersHealth(data);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setWorkersError(err instanceof Error ? err.message : 'Unable to load worker health telemetry.');
        }
      } finally {
        setWorkersLoading(false);
      }
    },
    [isAdmin],
  );

  const loadObservabilitySummary = useCallback(
    async (signal?: AbortSignal) => {
      if (!isAdmin) return;
      setObsLoading(true);
      setObsError(null);
      try {
        const data = await monitoringService.getObservabilitySummary(signal);
        setObservability(data);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          const msg = err instanceof Error ? err.message : 'Unable to load observability summary.';
          setObsError(msg);
        }
      } finally {
        setObsLoading(false);
      }
    },
    [isAdmin],
  );

  const loadApplicationLogs = useCallback(
    async (cursor: string | null, signal?: AbortSignal) => {
      if (!isAdmin) return;
      setLogsLoading(true);
      setLogsError(null);
      try {
        const page = await monitoringService.listApplicationLogs(
          {
            pageSize: 15,
            cursor,
            level: appliedFilters.level || undefined,
            correlationId: appliedFilters.correlationId || undefined,
            search: appliedFilters.search || undefined,
            fromUtc: appliedFilters.fromUtc
              ? new Date(`${appliedFilters.fromUtc}T00:00:00Z`).toISOString()
              : undefined,
            toUtc: appliedFilters.toUtc
              ? new Date(`${appliedFilters.toUtc}T23:59:59.999Z`).toISOString()
              : undefined,
          },
          signal,
        );
        setLogs(page.items);
        setNextCursor(page.nextCursor);
        setHasMoreLogs(page.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setLogsError(err instanceof Error ? err.message : 'Unable to load application logs.');
        }
      } finally {
        setLogsLoading(false);
      }
    },
    [isAdmin, appliedFilters],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadWorkersHealth(controller.signal);
    void loadObservabilitySummary(controller.signal);
    return () => controller.abort();
  }, [loadWorkersHealth, loadObservabilitySummary]);

  useEffect(() => {
    const controller = new AbortController();
    void loadApplicationLogs(currentCursor, controller.signal);
    return () => controller.abort();
  }, [loadApplicationLogs, currentCursor]);

  const applyLogFilters = () => {
    setCursorHistory([null]);
    setCurrentCursor(null);
    setAppliedFilters({
      level: levelFilter,
      correlationId: correlationSearch,
      search: textSearch,
      fromUtc,
      toUtc,
    });
  };

  const readinessChecks = readiness?.checks ?? [];
  const detailedDeps = observability?.health?.dependencies ?? [];
  const apiPerf = observability?.apiPerformance;
  const dbDiag = observability?.databaseDiagnostics;
  const outboxStats = observability?.outbox;
  const webhookStats = observability?.webhookDeliveries;
  const providerStats = observability?.providerWebhooks;

  const logErrorCorrelationId =
    observability === null && obsError ? (obsError as unknown as ApiError)?.correlationId : undefined;

  return (
    <div>
      <PageHeader
        title="System & Worker Monitoring"
        subtitle="Live API liveness, SQL Server readiness, performance telemetry, background worker execution, and sanitized application logs."
        actions={
          <button
            type="button"
            className="btn"
            onClick={() => {
              void refreshHealth();
              if (isAdmin) {
                void loadWorkersHealth();
                void loadObservabilitySummary();
                void loadApplicationLogs(currentCursor);
              }
            }}
          >
            <RefreshCw size={15} />
            <span>Refresh All</span>
          </button>
        }
      />

      <MonitoringTabs />

      {healthError && <ErrorBanner message={healthError} onRetry={() => void refreshHealth()} />}
      {obsError && (
        <ErrorBanner
          title="Observability summary notice"
          message={obsError}
          correlationId={logErrorCorrelationId}
          onRetry={() => void loadObservabilitySummary()}
        />
      )}

      <div className="card-grid" style={{ marginBottom: '20px' }}>
        <article className="metric-card">
          <div className="metric-label">API Liveness (/health/live)</div>
          <div className="metric-value" style={{ fontSize: '1.25rem' }}>
            {healthLoading ? 'Checking...' : liveness?.status ?? 'Unavailable'}
          </div>
          <div className="metric-meta">
            <StatusBadge
              label={liveness?.status ?? 'Unavailable'}
              variant={getStatusBadgeVariant(liveness?.status ?? 'Unavailable')}
            />
          </div>
        </article>

        <article className="metric-card">
          <div className="metric-label">Database &amp; API Readiness (/health/ready)</div>
          <div className="metric-value" style={{ fontSize: '1.25rem' }}>
            {healthLoading ? 'Checking...' : readiness?.status ?? 'Unavailable'}
          </div>
          <div className="metric-meta">
            <StatusBadge
              label={readiness?.status ?? 'Unavailable'}
              variant={getStatusBadgeVariant(readiness?.status ?? 'Unavailable')}
            />
          </div>
        </article>

        <article className="metric-card">
          <div className="metric-label">Runtime Environment</div>
          <div className="metric-value" style={{ fontSize: '1.15rem' }}>
            {systemInfo?.service ?? 'PaymentGateway.API'}
          </div>
          <div className="metric-meta">
            {systemInfo
              ? `${systemInfo.environment} · v${systemInfo.version ?? '1.0'} · ${systemInfo.runtime ?? '.NET 10'}`
              : 'Runtime metadata unavailable'}
          </div>
        </article>

        {isAdmin && (
          <article className="metric-card">
            <div className="metric-label">24h App Log Severities</div>
            <div className="metric-value" style={{ fontSize: '1.25rem' }}>
              {obsLoading && !observability
                ? 'Loading...'
                : `${observability?.recentErrorCount ?? 0} Errors · ${observability?.recentWarningCount ?? 0} Warnings`}
            </div>
            <div className="metric-meta">Sanitized server-side Serilog stream</div>
          </article>
        )}
      </div>

      {isAdmin && (
        <div className="card-grid" style={{ marginBottom: '20px' }}>
          <article className="metric-card">
            <div className="metric-label">API Request Statistics</div>
            <div className="metric-value" style={{ fontSize: '1.25rem' }}>
              {apiPerf ? `${apiPerf.totalRequests} requests` : obsLoading ? 'Loading...' : 'Unavailable'}
            </div>
            <div className="metric-meta">
              {apiPerf
                ? `2xx: ${apiPerf.statusDistribution.status2xx} · 4xx: ${apiPerf.statusDistribution.status4xx} · 5xx: ${apiPerf.statusDistribution.status5xx}`
                : 'Low-cardinality HTTP telemetry'}
            </div>
          </article>

          <article className="metric-card">
            <div className="metric-label">API Response Time</div>
            <div className="metric-value" style={{ fontSize: '1.25rem' }}>
              {apiPerf ? `${apiPerf.avgDurationMs.toFixed(1)} ms avg` : obsLoading ? 'Loading...' : 'Unavailable'}
            </div>
            <div className="metric-meta">
              {apiPerf
                ? `P95: ${apiPerf.p95DurationMs.toFixed(1)} ms · Max: ${apiPerf.maxDurationMs.toFixed(1)} ms · Slow (>${apiPerf.slowRequestThresholdMs}ms): ${apiPerf.slowRequestCount}`
                : 'Response latency distribution'}
            </div>
          </article>

          <article className="metric-card">
            <div className="metric-label">Webhook &amp; Provider Status</div>
            <div className="metric-value" style={{ fontSize: '1.15rem' }}>
              {webhookStats
                ? `${webhookStats.succeeded} delivered · ${webhookStats.failedOrDeadLettered} failed`
                : obsLoading
                  ? 'Loading...'
                  : 'Unavailable'}
            </div>
            <div className="metric-meta">
              {webhookStats && providerStats
                ? `Retries: ${webhookStats.totalRetries} · Provider events: ${providerStats.processed}/${providerStats.totalReceived} (Invalid sig: ${providerStats.invalidSignature})`
                : 'Outbound & inbound webhook telemetry'}
            </div>
          </article>

          <article className="metric-card">
            <div className="metric-label">SQL &amp; Outbox Diagnostics</div>
            <div className="metric-value" style={{ fontSize: '1.15rem' }}>
              {dbDiag
                ? `${dbDiag.totalQueriesRecorded} SQL · ${dbDiag.avgQueryDurationMs.toFixed(1)} ms avg`
                : obsLoading
                  ? 'Loading...'
                  : 'Unavailable'}
            </div>
            <div className="metric-meta">
              {outboxStats && dbDiag
                ? `Outbox Pending/Failed: ${outboxStats.pending}/${outboxStats.failed} · Slow/Failed SQL: ${dbDiag.slowQueriesCount}/${dbDiag.failedQueriesCount}`
                : 'Database & Outbox health'}
            </div>
          </article>
        </div>
      )}

      <Card title="Health Dependency Checks">
        {healthLoading && detailedDeps.length === 0 ? (
          <LoadingSpinner label="Probing readiness dependencies..." />
        ) : detailedDeps.length === 0 && readinessChecks.length === 0 ? (
          <EmptyState
            title="No dependency entries reported"
            badgeText="Unavailable"
            description="Verify API readiness endpoint accessibility to inspect SQL Server dependency status."
          />
        ) : (
          <DataTableShell columns={['Dependency', 'Status', 'Duration (ms)', 'Description']}>
            {(detailedDeps.length > 0 ? detailedDeps : readinessChecks).map((entry) => (
              <tr key={entry.name}>
                <td className="mono">{entry.name}</td>
                <td>
                  <StatusBadge label={entry.status} variant={getStatusBadgeVariant(entry.status)} />
                </td>
                <td className="mono">{entry.durationMs.toFixed(1)} ms</td>
                <td>{entry.description ?? 'Operational'}</td>
              </tr>
            ))}
          </DataTableShell>
        )}
      </Card>

      {isAdmin && apiPerf && apiPerf.endpoints.length > 0 && (
        <div style={{ marginTop: '20px' }}>
          <Card title="Endpoint Performance Breakdown (Low-Cardinality Routes)">
            <DataTableShell
              columns={['Method', 'Route Template', 'Requests', 'Errors (5xx)', 'Slow Requests', 'Avg / P95 / Max (ms)']}
            >
              {apiPerf.endpoints.slice(0, 12).map((ep) => (
                <tr key={`${ep.method}:${ep.routeTemplate}`}>
                  <td className="mono">{ep.method}</td>
                  <td className="mono">{ep.routeTemplate}</td>
                  <td className="mono">{ep.requestCount}</td>
                  <td className="mono">{ep.errorCount}</td>
                  <td className="mono">{ep.slowRequestCount}</td>
                  <td className="mono">
                    {ep.avgDurationMs.toFixed(1)} / {ep.p95DurationMs.toFixed(1)} / {ep.maxDurationMs.toFixed(1)}
                  </td>
                </tr>
              ))}
            </DataTableShell>
          </Card>
        </div>
      )}

      {isAdmin && (
        <div style={{ marginTop: '20px' }}>
          <Card
            title="Background Worker Health (OutboxWorker, WebhookDeliveryWorker, ReconciliationWorker)"
            action={
              workersHealth ? (
                <span style={{ fontSize: '0.8rem', color: 'var(--text-muted)' }}>
                  Checked: {formatUtcTimestamp(workersHealth.checkedAtUtc)}
                </span>
              ) : undefined
            }
          >
            {workersError && (
              <ErrorBanner message={workersError} onRetry={() => void loadWorkersHealth()} />
            )}

            {workersLoading ? (
              <LoadingSpinner label="Checking background worker heartbeats and queues..." />
            ) : !workersHealth || workersHealth.workers.length === 0 ? (
              <EmptyState
                title="Worker telemetry unavailable"
                badgeText="Unavailable"
                description="No worker telemetry records were returned by GET /api/v1/admin/workers/health."
              />
            ) : (
              <DataTableShell
                columns={[
                  'Worker',
                  'Status',
                  'Last Execution (UTC)',
                  'Last Succeeded (UTC)',
                  'Last Failure (UTC)',
                  'Workload & Cycles',
                  'Diagnostics',
                ]}
              >
                {workersHealth.workers.map((w) => (
                  <tr key={w.workerName}>
                    <td>
                      <div className="mono" style={{ fontWeight: 600 }}>{w.workerName}</div>
                      <div style={{ fontSize: '0.76rem', color: 'var(--text-muted)' }}>
                        {w.pollIntervalSeconds ? `Interval: ${w.pollIntervalSeconds}s` : 'Interval: Unavailable'}
                        {w.lastCycleDurationMs !== null && w.lastCycleDurationMs !== undefined
                          ? ` · Last: ${w.lastCycleDurationMs} ms`
                          : ''}
                      </div>
                    </td>
                    <td>
                      <StatusBadge label={w.currentStatus} variant={getStatusBadgeVariant(w.currentStatus)} />
                    </td>
                    <td style={{ fontSize: '0.8rem' }}>
                      {w.lastExecutionAtUtc ? formatUtcTimestamp(w.lastExecutionAtUtc) : 'Unavailable'}
                    </td>
                    <td style={{ fontSize: '0.8rem' }}>
                      {w.lastSucceededAtUtc ? formatUtcTimestamp(w.lastSucceededAtUtc) : 'Unavailable'}
                    </td>
                    <td style={{ fontSize: '0.8rem' }}>
                      {w.lastFailedAtUtc ? formatUtcTimestamp(w.lastFailedAtUtc) : 'None'}
                    </td>
                    <td style={{ fontSize: '0.8rem' }}>
                      <div>
                        Pending: <strong className="mono">{w.pendingWorkload}</strong> · Failed:{' '}
                        <strong className="mono">{w.failedWorkload}</strong>
                      </div>
                      <div style={{ color: 'var(--text-muted)' }}>
                        Processed: <span className="mono">{w.processedCount}</span>
                        {typeof w.successfulCycles === 'number' && typeof w.failedCycles === 'number'
                          ? ` · Cycles OK/Fail: ${w.successfulCycles}/${w.failedCycles}`
                          : ''}
                      </div>
                    </td>
                    <td style={{ fontSize: '0.78rem', maxWidth: '280px' }}>
                      <div>{w.lastErrorSummary ?? w.statusNote}</div>
                    </td>
                  </tr>
                ))}
              </DataTableShell>
            )}
          </Card>
        </div>
      )}

      {isAdmin && (
        <div style={{ marginTop: '20px' }}>
          <Card title="Recent Application Logs (Sanitized Server Stream)">
            <div className="filters-row" style={{ marginBottom: '14px', display: 'flex', flexWrap: 'wrap', gap: '8px' }}>
              <select
                className="input-control"
                aria-label="Log severity filter"
                value={levelFilter}
                onChange={(e) => setLevelFilter(e.target.value)}
              >
                <option value="">All Severities</option>
                <option value="Error">Error</option>
                <option value="Warning">Warning</option>
                <option value="Critical">Critical</option>
                <option value="Information">Information</option>
                <option value="Debug">Debug</option>
              </select>

              <input
                type="text"
                className="input-control"
                aria-label="Correlation ID search"
                placeholder="Filter by Correlation ID"
                value={correlationSearch}
                onChange={(e) => setCorrelationSearch(e.target.value)}
              />

              <input
                type="text"
                className="input-control"
                aria-label="Log text search"
                placeholder="Search message or category"
                value={textSearch}
                onChange={(e) => setTextSearch(e.target.value)}
              />

              <input
                type="date"
                className="input-control"
                aria-label="Logs from date"
                value={fromUtc}
                onChange={(e) => setFromUtc(e.target.value)}
              />

              <input
                type="date"
                className="input-control"
                aria-label="Logs to date"
                value={toUtc}
                onChange={(e) => setToUtc(e.target.value)}
              />

              <button type="button" className="btn btn-secondary" onClick={applyLogFilters}>
                Filter Logs
              </button>
            </div>

            {logsError && (
              <ErrorBanner message={logsError} onRetry={() => void loadApplicationLogs(currentCursor)} />
            )}

            {logsLoading ? (
              <LoadingSpinner label="Loading application logs..." />
            ) : logs.length === 0 ? (
              <EmptyState
                title="No application logs matched"
                badgeText="Empty"
                description="No sanitized log records matched the selected severity, correlation ID, or UTC date filters."
              />
            ) : (
              <>
                <DataTableShell
                  columns={['Timestamp (UTC)', 'Level', 'Application', 'Correlation ID', 'Category', 'Message']}
                >
                  {logs.map((entry) => (
                    <tr key={entry.id}>
                      <td style={{ fontSize: '0.78rem', whiteSpace: 'nowrap' }}>
                        {formatUtcTimestamp(entry.timestampUtc)}
                      </td>
                      <td>
                        <StatusBadge
                          label={entry.level}
                          variant={
                            entry.level === 'Error' || entry.level === 'Critical'
                              ? 'danger'
                              : entry.level === 'Warning'
                                ? 'warning'
                                : 'neutral'
                          }
                        />
                      </td>
                      <td style={{ fontSize: '0.78rem' }}>{entry.application}</td>
                      <td className="mono" style={{ fontSize: '0.76rem' }}>
                        {entry.correlationId ?? '—'}
                      </td>
                      <td className="mono" style={{ fontSize: '0.76rem' }}>
                        {entry.category}
                      </td>
                      <td style={{ fontSize: '0.8rem', maxWidth: '420px' }}>
                        <div>{entry.message}</div>
                        {entry.exceptionSummary && (
                          <div style={{ fontSize: '0.74rem', color: 'var(--danger-text)', marginTop: '2px' }}>
                            {entry.exceptionSummary}
                          </div>
                        )}
                      </td>
                    </tr>
                  ))}
                </DataTableShell>

                <div style={{ display: 'flex', justifyContent: 'flex-end', gap: '8px', marginTop: '12px' }}>
                  <button
                    type="button"
                    className="btn btn-sm"
                    disabled={cursorHistory.length <= 1}
                    onClick={() => {
                      const prevHistory = cursorHistory.slice(0, -1);
                      setCursorHistory(prevHistory);
                      setCurrentCursor(prevHistory[prevHistory.length - 1] ?? null);
                    }}
                  >
                    Previous
                  </button>
                  <button
                    type="button"
                    className="btn btn-sm"
                    disabled={!hasMoreLogs || !nextCursor}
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
        </div>
      )}

      {clientErrors.length > 0 && (
        <div style={{ marginTop: '20px' }}>
          <Card
            title="Frontend Session Diagnostics (Local Browser Buffer)"
            action={
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => errorMonitor.clear()}
              >
                <Trash2 size={13} />
                <span>Clear</span>
              </button>
            }
          >
            <DataTableShell columns={['Timestamp (UTC)', 'Source', 'Endpoint / Status', 'Correlation ID', 'Sanitized Message']}>
              {clientErrors.slice(0, 15).map((err) => (
                <tr key={err.id}>
                  <td style={{ fontSize: '0.78rem' }}>{formatUtcTimestamp(err.timestampUtc)}</td>
                  <td className="mono" style={{ fontSize: '0.76rem' }}>{err.source}</td>
                  <td className="mono" style={{ fontSize: '0.76rem' }}>
                    {err.endpoint ? `${err.endpoint} (${err.status ?? 'ERR'})` : 'UI Runtime'}
                  </td>
                  <td className="mono" style={{ fontSize: '0.76rem' }}>{err.correlationId ?? '—'}</td>
                  <td style={{ fontSize: '0.8rem' }}>{err.message}</td>
                </tr>
              ))}
            </DataTableShell>
          </Card>
        </div>
      )}
    </div>
  );
}

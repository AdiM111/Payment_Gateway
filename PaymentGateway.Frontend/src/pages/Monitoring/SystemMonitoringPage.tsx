import { useCallback, useEffect, useState } from 'react';
import { RefreshCw } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useApiHealth } from '../../hooks/useApiHealth';
import { useAuth } from '../../contexts/AuthContext';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { monitoringService } from '../../services/monitoringService';
import type { AdminWorkersHealthResponseDto } from '../../types/system';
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

  useEffect(() => {
    const controller = new AbortController();
    void loadWorkersHealth(controller.signal);
    return () => controller.abort();
  }, [loadWorkersHealth]);

  const readinessChecks = readiness?.checks ?? [];

  return (
    <div>
      <PageHeader
        title="System & Worker Monitoring"
        subtitle="Live API liveness, SQL Server readiness, runtime diagnostics, and genuine background worker execution telemetry."
        actions={
          <button
            type="button"
            className="btn"
            onClick={() => {
              void refreshHealth();
              if (isAdmin) void loadWorkersHealth();
            }}
          >
            <RefreshCw size={15} />
            <span>Refresh All</span>
          </button>
        }
      />

      <MonitoringTabs />

      {healthError && <ErrorBanner message={healthError} onRetry={() => void refreshHealth()} />}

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
      </div>

      <Card title="Health Dependency Checks">
        {healthLoading ? (
          <LoadingSpinner label="Probing readiness dependencies..." />
        ) : readinessChecks.length === 0 ? (
          <EmptyState
            title="No dependency entries reported"
            badgeText="Unavailable"
            description="Verify API readiness endpoint accessibility to inspect SQL Server dependency status."
          />
        ) : (
          <DataTableShell columns={['Dependency', 'Status', 'Duration (ms)', 'Description']}>
            {readinessChecks.map((entry) => (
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
                  'Workload & Stats',
                  'Diagnostics',
                ]}
              >
                {workersHealth.workers.map((w) => (
                  <tr key={w.workerName}>
                    <td>
                      <div className="mono" style={{ fontWeight: 600 }}>{w.workerName}</div>
                      <div style={{ fontSize: '0.76rem', color: 'var(--text-muted)' }}>
                        {w.pollIntervalSeconds ? `Interval: ${w.pollIntervalSeconds}s` : 'Interval: Unavailable'}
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
                        Processed total: <span className="mono">{w.processedCount}</span>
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
    </div>
  );
}

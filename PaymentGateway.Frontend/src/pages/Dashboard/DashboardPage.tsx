import { useCallback, useEffect, useMemo, useState } from 'react';
import { RefreshCw } from 'lucide-react';
import {
  ErrorBanner,
  MissingApiNotice,
  PageHeader,
} from '../../components/common';
import {
  DashboardCharts,
  DashboardDateFilter,
  DashboardKpiGrid,
  RecentActivitiesCard,
  RecentTransactionsCard,
} from '../../components/dashboard';
import { useAuth } from '../../contexts/AuthContext';
import { useApiHealth } from '../../hooks/useApiHealth';
import {
  dashboardService,
  type DashboardSnapshotResult,
} from '../../services/dashboardService';
import {
  buildDailyAnalyticsSeries,
  buildRecentActivities,
  buildStatusDistribution,
  computeDashboardSummary,
  computePresetDateRange,
  type DateRangeSelection,
} from '../../utils/dashboardAnalytics';

const INITIAL_PRESET = computePresetDateRange('30d');

export function DashboardPage() {
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();
  const { liveness, readiness, systemInfo, refresh: refreshHealth } = useApiHealth();

  const canReadPayments = isMerchant && hasScope('payments:read');
  const canReadWebhooks = isMerchant && hasScope('webhooks:read');

  const [dateRange, setDateRange] = useState<DateRangeSelection>({
    preset: '30d',
    ...INITIAL_PRESET,
  });
  const [selectedCurrency, setSelectedCurrency] = useState('USD');
  const [loading, setLoading] = useState(false);
  const [snapshot, setSnapshot] = useState<DashboardSnapshotResult>({
    merchants: null,
    merchantsHasMore: false,
    payments: [],
    paymentsHasMore: false,
    deliveries: [],
    errors: [],
  });

  const loadDashboard = useCallback(
    async (range: DateRangeSelection, signal?: AbortSignal) => {
      setLoading(true);
      try {
        const result = await dashboardService.fetchSnapshot({
          isAdmin,
          canReadPayments,
          canReadWebhooks,
          fromUtc: range.fromUtc,
          toUtc: range.toUtc,
          signal,
        });
        setSnapshot(result);
      } catch (err) {
        if ((err as { name?: string })?.name !== 'CanceledError') {
          setSnapshot((prev) => ({
            ...prev,
            errors: [err instanceof Error ? err.message : 'Failed to refresh dashboard data.'],
          }));
        }
      } finally {
        setLoading(false);
      }
    },
    [isAdmin, canReadPayments, canReadWebhooks],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDashboard(dateRange, controller.signal);
    return () => controller.abort();
  }, [loadDashboard, dateRange]);

  const metrics = useMemo(
    () =>
      computeDashboardSummary(
        snapshot.merchants,
        snapshot.merchantsHasMore,
        snapshot.payments,
        snapshot.paymentsHasMore,
      ),
    [snapshot],
  );

  const availableCurrencies = useMemo(() => {
    const set = new Set(snapshot.payments.map((p) => p.currency.toUpperCase()));
    return Array.from(set).sort();
  }, [snapshot.payments]);

  const activeCurrency = useMemo(() => {
    if (availableCurrencies.includes(selectedCurrency)) return selectedCurrency;
    return availableCurrencies[0] ?? merchantProfile?.allowedCurrencies[0] ?? 'USD';
  }, [availableCurrencies, selectedCurrency, merchantProfile]);

  const dailySeries = useMemo(
    () => buildDailyAnalyticsSeries(snapshot.payments, activeCurrency),
    [snapshot.payments, activeCurrency],
  );

  const statusDistribution = useMemo(
    () => buildStatusDistribution(snapshot.payments),
    [snapshot.payments],
  );

  const activities = useMemo(
    () =>
      buildRecentActivities(
        snapshot.merchants ?? [],
        snapshot.payments,
        snapshot.deliveries,
        10,
      ),
    [snapshot.merchants, snapshot.payments, snapshot.deliveries],
  );

  const handleRefreshAll = () => {
    void refreshHealth();
    void loadDashboard(dateRange);
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Platform Dashboard"
        subtitle="Live operational KPIs, date-filtered payment analytics, and recent events from Payment Gateway APIs."
        actions={
          <button
            type="button"
            className="btn"
            onClick={handleRefreshAll}
            disabled={loading}
          >
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
        }
      />

      <DashboardDateFilter value={dateRange} onChange={setDateRange} />

      <MissingApiNotice
        title="Server-side cross-merchant aggregation & refund summary endpoints missing"
        description="Centralized server-side summary/analytics endpoints are not implemented in backend Phases 1–6. Metrics and charts below aggregate bounded real pages (up to 100 payments within the selected UTC range, up to 100 merchants for Admin sessions, and up to 50 webhook deliveries)."
        missingEndpoints={[
          'GET /api/v1/admin/dashboard/summary',
          'GET /api/v1/admin/dashboard/analytics',
          'GET /api/v1/admin/payments',
          'GET /api/v1/admin/refunds',
          'GET /api/v1/admin/audit-logs',
        ]}
      />

      {snapshot.errors.length > 0 && (
        <ErrorBanner
          title="Dashboard API warning"
          message={snapshot.errors.join(' | ')}
          onRetry={handleRefreshAll}
        />
      )}

      <DashboardKpiGrid
        metrics={metrics}
        loading={loading && snapshot.payments.length === 0 && snapshot.merchants === null}
        isAdmin={isAdmin}
        canReadPayments={canReadPayments}
        livenessStatus={liveness?.status}
        readinessStatus={readiness?.status}
      />

      <DashboardCharts
        canReadPayments={canReadPayments}
        currencies={availableCurrencies}
        selectedCurrency={activeCurrency}
        onSelectCurrency={setSelectedCurrency}
        dailySeries={dailySeries}
        statusDistribution={statusDistribution}
      />

      <div className="two-col-grid">
        <RecentTransactionsCard
          payments={snapshot.payments}
          canReadPayments={canReadPayments}
          merchantName={merchantProfile?.name}
        />

        <RecentActivitiesCard
          activities={activities}
          phase={systemInfo?.phase}
          environment={systemInfo?.environment}
        />
      </div>
    </div>
  );
}

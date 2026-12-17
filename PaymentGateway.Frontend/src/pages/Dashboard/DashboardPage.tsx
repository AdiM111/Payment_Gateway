import type { AxiosError } from 'axios';
import { Calendar, RefreshCw } from 'lucide-react';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { PageHeader } from '../../components/common';
import { DashboardCharts } from '../../components/dashboard/DashboardCharts';
import { DashboardKpiGrid } from '../../components/dashboard/DashboardKpiGrid';
import { RecentActivitiesCard } from '../../components/dashboard/RecentActivitiesCard';
import { RecentTransactionsCard } from '../../components/dashboard/RecentTransactionsCard';
import { useAuth } from '../../contexts/AuthContext';
import {
  ApiError,
  isRequestCanceled,
  normalizeApiError,
} from '../../services/api/apiErrorHandler';
import {
  dashboardService,
  type DashboardSnapshot,
} from '../../services/dashboardService';
import type { ApiProblemDetails } from '../../types/gateway';
import {
  buildAdminRecentActivities,
  buildDailyAnalyticsSeries,
  buildRecentActivities,
  buildStatusDistribution,
  computeDashboardSummary,
  computePresetDateRange,
  mapAdminAnalyticsToSeries,
  mapAdminSummaryToMetrics,
  validateCustomDateRange,
  type DatePreset,
} from '../../utils/dashboardAnalytics';

const INITIAL_PRESET: DatePreset = '30d';

export function DashboardPage() {
  const { isAdmin, hasScope, isLoading: authLoading } = useAuth();
  const canReadPayments = hasScope('payments:read');
  const canReadWebhooks = hasScope('webhooks:read');

  const initialRange = useMemo(() => computePresetDateRange('30d'), []);
  const [preset, setPreset] = useState<DatePreset>(INITIAL_PRESET);
  const [fromUtc, setFromUtc] = useState<string>(initialRange.fromUtc);
  const [toUtc, setToUtc] = useState<string>(initialRange.toUtc);
  const [customStart, setCustomStart] = useState<string>(initialRange.fromUtc.slice(0, 10));
  const [customEnd, setCustomEnd] = useState<string>(initialRange.toUtc.slice(0, 10));
  const [rangeError, setRangeError] = useState<string | null>(null);
  const [selectedCurrency, setSelectedCurrency] = useState<string>('USD');

  const [snapshot, setSnapshot] = useState<DashboardSnapshot | null>(null);
  const [loading, setLoading] = useState<boolean>(true);
  const [fatalError, setFatalError] = useState<string | null>(null);
  const [reloadToken, setReloadToken] = useState<number>(0);

  const applyPreset = (nextPreset: Exclude<DatePreset, 'custom'>) => {
    const computed = computePresetDateRange(nextPreset);
    setPreset(nextPreset);
    setFromUtc(computed.fromUtc);
    setToUtc(computed.toUtc);
    setCustomStart(computed.fromUtc.slice(0, 10));
    setCustomEnd(computed.toUtc.slice(0, 10));
    setRangeError(null);
  };

  const applyCustomRange = () => {
    const result = validateCustomDateRange(customStart, customEnd);
    if (!result.valid) {
      setRangeError(result.error);
      return;
    }

    setPreset('custom');
    setFromUtc(result.fromUtc);
    setToUtc(result.toUtc);
    setRangeError(null);
  };

  const loadDashboard = useCallback(
    async (signal: AbortSignal) => {
      setLoading(true);
      setFatalError(null);
      try {
        const result = await dashboardService.fetchSnapshot(
          {
            fromUtc,
            toUtc,
            isAdmin,
            canReadPayments,
            canReadWebhooks,
          },
          signal,
        );
        setSnapshot(result);

        if (result.mode === 'admin' && result.adminAnalytics) {
          const available = result.adminAnalytics.availableCurrencies ?? [];
          if (available.length > 0 && !available.includes(selectedCurrency)) {
            setSelectedCurrency(result.adminAnalytics.selectedCurrency ?? available[0]);
          }
        } else if (result.payments.length > 0) {
          const available = Array.from(
            new Set(result.payments.map((p) => p.currency.toUpperCase())),
          );
          if (!available.includes(selectedCurrency)) {
            setSelectedCurrency(available[0]);
          }
        }
      } catch (err) {
        if (!isRequestCanceled(err)) {
          const apiError =
            err instanceof ApiError
              ? err
              : normalizeApiError(err as AxiosError<ApiProblemDetails>);
          setFatalError(apiError.message);
        }
      } finally {
        if (!signal.aborted) {
          setLoading(false);
        }
      }
    },
    [canReadPayments, canReadWebhooks, fromUtc, isAdmin, toUtc, selectedCurrency],
  );

  useEffect(() => {
    if (authLoading) return;
    const controller = new AbortController();
    void loadDashboard(controller.signal);
    return () => controller.abort();
  }, [authLoading, loadDashboard, reloadToken]);

  const metrics = useMemo(() => {
    if (!snapshot) return null;
    if (snapshot.mode === 'admin') {
      if (!snapshot.adminSummary) return null;
      return mapAdminSummaryToMetrics(snapshot.adminSummary);
    }
    return computeDashboardSummary(
      snapshot.merchants,
      snapshot.merchantsHasMore,
      snapshot.payments,
      snapshot.paymentsHasMore,
    );
  }, [snapshot]);

  const currencies = useMemo(() => {
    if (!snapshot) return [];
    if (snapshot.mode === 'admin') {
      return snapshot.adminAnalytics?.availableCurrencies ?? [];
    }
    return Array.from(
      new Set(snapshot.payments.map((p) => p.currency.toUpperCase())),
    ).sort();
  }, [snapshot]);

  const activeCurrency = currencies.includes(selectedCurrency)
    ? selectedCurrency
    : (currencies[0] ?? 'USD');

  const { dailySeries, statusDistribution } = useMemo(() => {
    if (!snapshot) {
      return { dailySeries: [], statusDistribution: [] };
    }
    if (snapshot.mode === 'admin') {
      if (!snapshot.adminAnalytics) {
        return { dailySeries: [], statusDistribution: [] };
      }
      return mapAdminAnalyticsToSeries(snapshot.adminAnalytics, activeCurrency);
    }
    return {
      dailySeries: buildDailyAnalyticsSeries(snapshot.payments, activeCurrency),
      statusDistribution: buildStatusDistribution(snapshot.payments),
    };
  }, [activeCurrency, snapshot]);

  const activities = useMemo(() => {
    if (!snapshot) return [];
    if (snapshot.mode === 'admin') {
      return buildAdminRecentActivities(
        snapshot.merchants ?? [],
        snapshot.recentTransactions.map((tx) => ({
          publicId: tx.publicId,
          merchantPublicId: tx.merchantPublicId ?? '',
          merchantName: tx.merchantName ?? tx.merchantPublicId ?? '',
          merchantReference: null,
          amount: tx.amount,
          currency: tx.currency,
          capturedAmount: tx.amount,
          refundedAmount: 0,
          status: tx.status,
          provider: '',
          providerReference: null,
          createdAtUtc: tx.createdAtUtc,
          updatedAtUtc: null,
          isSimulatedProvider: false,
        })),
        snapshot.adminRefunds,
        snapshot.adminDeliveries,
        10,
      );
    }
    return buildRecentActivities(
      snapshot.merchants ?? [],
      snapshot.payments,
      snapshot.deliveries,
      10,
    );
  }, [snapshot]);

  const combinedErrors = snapshot?.errors ?? [];

  return (
    <div className="dashboard-stack">
      <PageHeader
        title="Platform Dashboard"
        subtitle={
          isAdmin
            ? `Cross-merchant UTC analytics (${fromUtc.slice(0, 10)} to ${toUtc.slice(0, 10)})`
            : `Merchant analytics and payment activity (${fromUtc.slice(0, 10)} to ${toUtc.slice(0, 10)})`
        }
        actions={
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => setReloadToken((v) => v + 1)}
            disabled={loading}
          >
            <RefreshCw size={15} />
            <span>{loading ? 'Refreshing...' : 'Refresh'}</span>
          </button>
        }
      />

      <section className="card" aria-label="Dashboard date range filter">
        <div className="card-body">
          <div className="filter-bar">
            <div className="filter-presets" role="group" aria-label="Date range presets">
              <Calendar size={16} color="var(--text-muted)" aria-hidden="true" />
              {(['today', '7d', '30d', '90d'] as const).map((option) => (
                <button
                  key={option}
                  type="button"
                  className={`filter-pill ${preset === option ? 'active' : ''}`}
                  onClick={() => applyPreset(option)}
                >
                  {option === 'today'
                    ? 'Today'
                    : option === '7d'
                      ? 'Last 7 Days'
                      : option === '30d'
                        ? 'Last 30 Days'
                        : 'Last 90 Days'}
                </button>
              ))}
            </div>

            <div className="custom-date-group">
              <label className="sr-only" htmlFor="dash-from-date">
                Start date
              </label>
              <span className="inline-date-field">From</span>
              <input
                id="dash-from-date"
                type="date"
                className="input-control"
                value={customStart}
                onChange={(e) => setCustomStart(e.target.value)}
                aria-label="Custom start date"
              />
              <span className="inline-date-field">to</span>
              <label className="sr-only" htmlFor="dash-to-date">
                End date
              </label>
              <input
                id="dash-to-date"
                type="date"
                className="input-control"
                value={customEnd}
                onChange={(e) => setCustomEnd(e.target.value)}
                aria-label="Custom end date"
              />
              <button type="button" className="btn btn-secondary" onClick={applyCustomRange}>
                Apply Custom
              </button>
            </div>
          </div>
        </div>
      </section>

      {rangeError ? (
        <div className="alert-banner alert-danger" role="alert">
          {rangeError}
        </div>
      ) : null}

      {fatalError ? (
        <div className="alert-banner alert-danger" role="alert">
          <span>Failed to load dashboard metrics: {fatalError}</span>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => setReloadToken((v) => v + 1)}
          >
            Retry
          </button>
        </div>
      ) : null}

      {combinedErrors.length > 0 ? (
        <div className="alert-banner alert-warning" role="alert">
          <span>{combinedErrors.join(' · ')}</span>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => setReloadToken((v) => v + 1)}
          >
            Retry
          </button>
        </div>
      ) : null}

      <DashboardKpiGrid
        loading={loading || authLoading}
        metrics={metrics}
        canReadPayments={canReadPayments}
        isAdmin={isAdmin}
        summaryError={snapshot?.summaryError}
        permissionDenied={snapshot?.permissionDenied}
      />

      <DashboardCharts
        dailySeries={dailySeries}
        statusDistribution={statusDistribution}
        currencies={currencies}
        selectedCurrency={activeCurrency}
        onSelectCurrency={setSelectedCurrency}
        canReadPayments={canReadPayments}
        isAdmin={isAdmin}
        analyticsError={snapshot?.analyticsError}
        loading={loading || authLoading}
      />

      <div className="two-col-grid">
        <RecentTransactionsCard
          transactions={snapshot?.recentTransactions ?? []}
          canReadPayments={canReadPayments}
          isAdmin={isAdmin}
          loading={loading || authLoading}
        />
        <RecentActivitiesCard activities={activities} />
      </div>
    </div>
  );
}

import { Card } from '../common';
import type { DashboardSummaryMetrics } from '../../utils/dashboardAnalytics';

interface DashboardKpiGridProps {
  metrics: DashboardSummaryMetrics;
  loading: boolean;
  isAdmin: boolean;
  canReadPayments: boolean;
  livenessStatus?: string;
  readinessStatus?: string;
}

export function DashboardKpiGrid({
  metrics,
  loading,
  isAdmin,
  canReadPayments,
  livenessStatus,
  readinessStatus,
}: DashboardKpiGridProps) {
  if (loading) {
    return (
      <div className="kpi-grid" aria-busy="true" aria-label="Loading summary metrics">
        {Array.from({ length: 9 }).map((_, idx) => (
          <div key={idx} className="skeleton-card">
            <div className="skeleton-line skeleton-short" />
            <div className="skeleton-line skeleton-tall" />
            <div className="skeleton-line skeleton-medium" />
          </div>
        ))}
      </div>
    );
  }

  const volumeDisplay =
    !canReadPayments
      ? 'N/A'
      : metrics.volumeByCurrency.length === 0
        ? '0.00'
        : metrics.volumeByCurrency.map((v) => v.formattedCaptured).join(' · ');

  const refundVolumeDisplay =
    !canReadPayments
      ? 'N/A'
      : metrics.volumeByCurrency.filter((v) => v.refundedMinorUnits > 0).length === 0
        ? `${metrics.refundedPaymentsCount} (0 refunded)`
        : `${metrics.refundedPaymentsCount} (${metrics.volumeByCurrency
            .filter((v) => v.refundedMinorUnits > 0)
            .map((v) => v.formattedRefunded)
            .join(' · ')})`;

  return (
    <div className="kpi-grid">
      <Card title="Total Merchants">
        <div className="metric-value">
          {isAdmin && metrics.totalMerchants !== null
            ? `${metrics.totalMerchants}${metrics.merchantsHasMore ? '+' : ''}`
            : 'N/A'}
        </div>
        <div className="metric-caption">
          {isAdmin
            ? 'Provisioned tenants via /api/v1/admin/merchants'
            : 'Requires Admin Key (X-Admin-Key)'}
        </div>
      </Card>

      <Card title="Active Merchants">
        <div className="metric-value">
          {isAdmin && metrics.activeMerchants !== null ? metrics.activeMerchants : 'N/A'}
        </div>
        <div className="metric-caption">
          {isAdmin ? 'Merchants currently in Active state' : 'Requires Admin Key'}
        </div>
      </Card>

      <Card title="Total Payments">
        <div className="metric-value">
          {canReadPayments ? `${metrics.totalPayments}${metrics.paymentsHasMore ? '+' : ''}` : 'N/A'}
        </div>
        <div className="metric-caption">
          {canReadPayments
            ? 'Payments within selected UTC window'
            : 'Requires Merchant Key (payments:read)'}
        </div>
      </Card>

      <Card title="Successful Payments">
        <div className="metric-value" style={{ color: 'var(--success-text)' }}>
          {canReadPayments ? metrics.successfulPayments : 'N/A'}
        </div>
        <div className="metric-caption">
          Authorized, Captured, PartiallyRefunded, or Refunded only
        </div>
      </Card>

      <Card title="Failed Payments">
        <div className="metric-value" style={{ color: 'var(--danger-text)' }}>
          {canReadPayments ? metrics.failedPayments : 'N/A'}
        </div>
        <div className="metric-caption">Explicitly declined or failed payments</div>
      </Card>

      <Card title="Pending Payments">
        <div className="metric-value" style={{ color: 'var(--warning-text)' }}>
          {canReadPayments ? metrics.pendingPayments : 'N/A'}
        </div>
        <div className="metric-caption">Created, RequiresAction, or Processing</div>
      </Card>

      <Card title="Total Payment Volume">
        <div className="metric-value mono" style={{ fontSize: '1.15rem' }}>
          {volumeDisplay}
        </div>
        <div className="metric-caption">
          Gross captured payment volume (distinct from platform fee revenue)
        </div>
      </Card>

      <Card title="Total Refunds">
        <div className="metric-value" style={{ fontSize: '1.15rem' }}>
          {refundVolumeDisplay}
        </div>
        <div className="metric-caption">
          Refunded payments on loaded page (global refund count requires /api/v1/admin/refunds)
        </div>
      </Card>

      <Card title="Payment Success Rate">
        <div className="metric-value">
          {canReadPayments && metrics.successRatePercent !== null
            ? `${metrics.successRatePercent}%`
            : 'N/A'}
        </div>
        <div className="metric-caption">
          API: {livenessStatus ?? 'Unknown'} · DB: {readinessStatus ?? 'Unknown'}
        </div>
      </Card>
    </div>
  );
}

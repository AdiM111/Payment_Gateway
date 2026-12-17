import { memo, type ReactNode } from 'react';
import {
  Activity,
  Building2,
  CheckCircle2,
  Clock,
  CreditCard,
  DollarSign,
  Percent,
  RotateCcw,
  XCircle,
} from 'lucide-react';
import type { DashboardSummaryMetrics } from '../../utils/dashboardAnalytics';

interface DashboardKpiGridProps {
  loading: boolean;
  metrics: DashboardSummaryMetrics | null;
  canReadPayments: boolean;
  isAdmin: boolean;
  summaryError?: string | null;
  permissionDenied?: boolean;
}

interface KpiCardItemProps {
  title: string;
  value: string;
  description: string;
  icon: ReactNode;
}

function KpiCardItem({ title, value, description, icon }: KpiCardItemProps) {
  return (
    <article className="kpi-card">
      <div className="kpi-card-header">
        <span className="kpi-label">{title}</span>
        <span className="kpi-icon" aria-hidden="true">
          {icon}
        </span>
      </div>
      <div className="kpi-value">{value}</div>
      <div className="kpi-sublabel">{description}</div>
    </article>
  );
}

export const DashboardKpiGrid = memo(function DashboardKpiGrid({
  loading,
  metrics,
  canReadPayments,
  isAdmin,
  summaryError = null,
  permissionDenied = false,
}: DashboardKpiGridProps) {
  if (loading && !metrics) {
    return (
      <section className="kpi-grid" aria-label="Dashboard summary loading">
        {Array.from({ length: 9 }).map((_, idx) => (
          <div key={idx} className="kpi-card">
            <span className="kpi-label">Loading...</span>
            <div className="skeleton" style={{ width: '55%', height: '1.75rem' }} />
            <span className="kpi-sublabel">Aggregating platform metrics</span>
          </div>
        ))}
      </section>
    );
  }

  const hasPaymentScope = isAdmin || canReadPayments;
  const hasSummaryFailure = Boolean((summaryError || permissionDenied) && !metrics);

  const merchantCountValue = (val: number | null | undefined) => {
    if (hasSummaryFailure) return 'Unavailable';
    if (val === null || val === undefined) return 'N/A';
    return `${val}${metrics?.merchantsHasMore ? '+' : ''}`;
  };

  const countSuffix = metrics?.paymentsHasMore ? '+' : '';

  const formatPaymentCount = (val: number | undefined) => {
    if (!hasPaymentScope) return 'N/A';
    if (hasSummaryFailure) return 'Unavailable';
    return `${val ?? 0}${countSuffix}`;
  };

  const formatVolume = () => {
    if (!hasPaymentScope) return 'N/A';
    if (hasSummaryFailure) return 'Unavailable';
    if (!metrics || metrics.volumeByCurrency.length === 0) {
      return '0.00';
    }
    return metrics.volumeByCurrency.map((v) => v.formattedCaptured).join(' · ');
  };

  const volumeSublabel = () => {
    if (permissionDenied) return 'Permission required (403 Forbidden)';
    if (summaryError && !metrics) return 'Summary API unavailable';
    if (!hasPaymentScope) return 'Requires payments:read scope';
    if (!metrics || metrics.volumeByCurrency.length === 0) {
      return 'Captured gross volume (all currencies)';
    }
    if (metrics.volumeByCurrency.length === 1) {
      return `${metrics.volumeByCurrency[0].currency} captured gross`;
    }
    return `Multi-currency: ${metrics.volumeByCurrency.map((v) => v.currency).join(', ')}`;
  };

  const refundsSublabel = () => {
    if (permissionDenied) return 'Permission required (403 Forbidden)';
    if (summaryError && !metrics) return 'Summary API unavailable';
    if (!hasPaymentScope) return 'Requires payments:read scope';
    if (!metrics) return 'No refunds in selected period';
    const nonZeroRefunds = metrics.volumeByCurrency.filter((v) => v.refundedMinorUnits > 0);
    if (nonZeroRefunds.length === 0) {
      return '0.00 refunded';
    }
    return `${nonZeroRefunds.map((v) => v.formattedRefunded).join(' · ')} refunded`;
  };

  const successRateValue = () => {
    if (!hasPaymentScope) return 'N/A';
    if (hasSummaryFailure) return 'Unavailable';
    if (!metrics || metrics.successRatePercent === null) return '0%';
    return `${metrics.successRatePercent}%`;
  };

  const successRateSublabel = () => {
    if (permissionDenied) return 'Permission required (403 Forbidden)';
    if (summaryError && !metrics) return 'Summary API unavailable';
    if (!hasPaymentScope) return 'Requires payments:read scope';
    if (!metrics || metrics.totalPayments === 0) {
      return 'No payments in selected period';
    }
    return 'Successful / Total payments';
  };

  const statusUnavailableText = permissionDenied
    ? 'Admin access required'
    : summaryError && !metrics
      ? 'Summary API error'
      : null;

  return (
    <section className="kpi-grid" aria-label="Dashboard summary KPIs">
      <KpiCardItem
        title="Total Merchants"
        value={merchantCountValue(metrics?.totalMerchants)}
        description={
          statusUnavailableText ??
          (isAdmin ? 'Server-side platform total' : 'Admin session required')
        }
        icon={<Building2 size={16} />}
      />

      <KpiCardItem
        title="Active Merchants"
        value={merchantCountValue(metrics?.activeMerchants)}
        description={statusUnavailableText ?? (isAdmin ? 'Status = Active' : 'Admin session required')}
        icon={<Activity size={16} />}
      />

      <KpiCardItem
        title="Total Payments"
        value={formatPaymentCount(metrics?.totalPayments)}
        description={
          statusUnavailableText ??
          (isAdmin
            ? 'Server-side UTC range count'
            : canReadPayments
              ? 'Scoped to UTC date range'
              : 'Requires payments:read scope')
        }
        icon={<CreditCard size={16} />}
      />

      <KpiCardItem
        title="Successful Payments"
        value={formatPaymentCount(metrics?.successfulPayments)}
        description="Authorized / Captured / Refunded"
        icon={<CheckCircle2 size={16} />}
      />

      <KpiCardItem
        title="Failed Payments"
        value={formatPaymentCount(metrics?.failedPayments)}
        description="Terminal status = Failed"
        icon={<XCircle size={16} />}
      />

      <KpiCardItem
        title="Pending Payments"
        value={formatPaymentCount(metrics?.pendingPayments)}
        description="Created / RequiresAction / Processing"
        icon={<Clock size={16} />}
      />

      <KpiCardItem
        title="Total Payment Volume"
        value={formatVolume()}
        description={volumeSublabel()}
        icon={<DollarSign size={16} />}
      />

      <KpiCardItem
        title="Total Refunds"
        value={formatPaymentCount(metrics?.totalRefunds)}
        description={refundsSublabel()}
        icon={<RotateCcw size={16} />}
      />

      <KpiCardItem
        title="Payment Success Rate"
        value={successRateValue()}
        description={successRateSublabel()}
        icon={<Percent size={16} />}
      />
    </section>
  );
});

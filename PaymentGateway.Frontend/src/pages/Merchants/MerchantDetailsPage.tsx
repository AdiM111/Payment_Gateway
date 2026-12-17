import { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ArrowLeft, Pencil, Power, RefreshCw } from 'lucide-react';
import {
  Card,
  ConfirmDialog,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { paymentService } from '../../services/paymentService';
import type {
  AdminMerchantPaymentSummaryDto,
  AdminPaymentSummaryDto,
  MerchantDto,
  PaymentDto,
} from '../../types/gateway';
import { computeDashboardSummary } from '../../utils/dashboardAnalytics';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

export function MerchantDetailsPage() {
  const { merchantId } = useParams<{ merchantId: string }>();
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();
  const { notify } = useToast();

  const [merchant, setMerchant] = useState<MerchantDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [confirmAction, setConfirmAction] = useState<'activate' | 'deactivate' | null>(null);
  const [updatingStatus, setUpdatingStatus] = useState(false);

  const [adminSummary, setAdminSummary] = useState<AdminMerchantPaymentSummaryDto | null>(null);
  const [adminRecentPayments, setAdminRecentPayments] = useState<AdminPaymentSummaryDto[]>([]);
  const [merchantPayments, setMerchantPayments] = useState<PaymentDto[]>([]);
  const [paymentsHasMore, setPaymentsHasMore] = useState(false);
  const [paymentsLoading, setPaymentsLoading] = useState(false);

  const canQueryScopedPayments =
    Boolean(merchantId) &&
    isMerchant &&
    merchantProfile?.merchantPublicId === merchantId &&
    hasScope('payments:read');

  const loadMerchant = useCallback(
    async (signal?: AbortSignal) => {
      if (!merchantId) return;
      setLoading(true);
      setError(null);
      try {
        const dto = await merchantService.getMerchant(merchantId, signal);
        setMerchant(dto);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load merchant details.');
        }
      } finally {
        setLoading(false);
      }
    },
    [merchantId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadMerchant(controller.signal);
    return () => controller.abort();
  }, [loadMerchant]);

  useEffect(() => {
    if (!merchantId) return;
    const controller = new AbortController();

    if (isAdmin) {
      setPaymentsLoading(true);
      Promise.all([
        merchantService.getMerchantPaymentSummary(merchantId, undefined, controller.signal),
        paymentService.listAdminPayments({ merchantId, pageSize: 10 }, controller.signal),
      ])
        .then(([summaryDto, paymentsPage]) => {
          setAdminSummary(summaryDto);
          setAdminRecentPayments(paymentsPage.items);
        })
        .catch(() => {
          setAdminSummary(null);
          setAdminRecentPayments([]);
        })
        .finally(() => setPaymentsLoading(false));
    } else if (canQueryScopedPayments) {
      setPaymentsLoading(true);
      paymentService
        .listPayments({ pageSize: 100 }, controller.signal)
        .then((res) => {
          setMerchantPayments(res.items);
          setPaymentsHasMore(res.hasMore);
        })
        .catch(() => {
          setMerchantPayments([]);
        })
        .finally(() => setPaymentsLoading(false));
    } else {
      setAdminSummary(null);
      setAdminRecentPayments([]);
      setMerchantPayments([]);
    }

    return () => controller.abort();
  }, [merchantId, isAdmin, canQueryScopedPayments]);

  const merchantScopedSummary = useMemo(
    () =>
      !isAdmin && canQueryScopedPayments
        ? computeDashboardSummary(
            merchant ? [merchant] : null,
            false,
            merchantPayments,
            paymentsHasMore,
          )
        : null,
    [isAdmin, canQueryScopedPayments, merchant, merchantPayments, paymentsHasMore],
  );

  const handleToggleStatus = async () => {
    if (!merchant || !confirmAction) return;
    setUpdatingStatus(true);
    try {
      const updated =
        confirmAction === 'activate'
          ? await merchantService.activateMerchant(merchant.publicId)
          : await merchantService.deactivateMerchant(merchant.publicId);
      setMerchant(updated);
      setConfirmAction(null);
      notify(
        confirmAction === 'activate' ? 'success' : 'warning',
        `Merchant ${confirmAction === 'activate' ? 'activated' : 'deactivated'}`,
        `${updated.name} status is now ${updated.status}.`,
      );
      await loadMerchant();
    } catch (err) {
      notify(
        'error',
        'Status update failed',
        err instanceof Error ? err.message : 'Could not update merchant status.',
      );
    } finally {
      setUpdatingStatus(false);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title={merchant ? merchant.name : 'Merchant Details'}
        subtitle={
          merchant ? `Tenant ID: ${merchant.publicId}` : 'Inspect merchant configuration and status.'
        }
        actions={
          <div className="row-actions">
            <Link to="/admin/merchants" className="btn">
              <ArrowLeft size={14} />
              <span>Back to Merchants</span>
            </Link>
            <button type="button" className="btn" onClick={() => void loadMerchant()} disabled={loading}>
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
            {merchant && merchant.status !== 'Closed' && (
              <>
                <Link to={`/admin/merchants/${merchant.publicId}/edit`} className="btn">
                  <Pencil size={14} />
                  <span>Edit Merchant</span>
                </Link>
                {merchant.status === 'Active' ? (
                  <button
                    type="button"
                    className="btn btn-danger"
                    onClick={() => setConfirmAction('deactivate')}
                  >
                    <Power size={14} />
                    <span>Deactivate</span>
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary"
                    onClick={() => setConfirmAction('activate')}
                  >
                    <Power size={14} />
                    <span>Activate</span>
                  </button>
                )}
              </>
            )}
          </div>
        }
      />

      {error && <ErrorBanner message={error} onRetry={() => void loadMerchant()} />}

      {loading ? (
        <Card>
          <LoadingSpinner label="Loading merchant details..." />
        </Card>
      ) : (
        merchant && (
          <>
            <Card title="Merchant Profile & Policies">
              <dl className="detail-grid">
                <div>
                  <dt className="text-muted">Merchant ID (Immutable)</dt>
                  <dd className="mono">{merchant.publicId}</dd>
                </div>
                <div>
                  <dt className="text-muted">Business Name</dt>
                  <dd>{merchant.name}</dd>
                </div>
                <div>
                  <dt className="text-muted">Account Status</dt>
                  <dd>
                    <StatusBadge
                      label={merchant.status}
                      variant={getStatusBadgeVariant(merchant.status)}
                    />
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Business Type</dt>
                  <dd>{merchant.businessType ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Contact Person</dt>
                  <dd>{merchant.contactPerson ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Contact Email</dt>
                  <dd>{merchant.email ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Phone</dt>
                  <dd className="mono">{merchant.phone ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Business Address</dt>
                  <dd>{merchant.businessAddress ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Allowed Currencies</dt>
                  <dd className="mono">{merchant.allowedCurrencies.join(', ')}</dd>
                </div>
                <div>
                  <dt className="text-muted">Default Provider</dt>
                  <dd>{merchant.defaultProvider ?? 'mock'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Max Payment Limit</dt>
                  <dd className="mono">
                    {merchant.maxPaymentAmountMinorUnits
                      ? `${merchant.maxPaymentAmountMinorUnits} minor units (${formatMinorUnits(
                          merchant.maxPaymentAmountMinorUnits,
                          merchant.allowedCurrencies[0] ?? 'USD',
                        )})`
                      : 'Unlimited'}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Allowed Return Domains</dt>
                  <dd className="mono">
                    {merchant.allowedReturnDomains.length > 0
                      ? merchant.allowedReturnDomains.join(', ')
                      : 'Any HTTPS domain (default)'}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Registration Date (UTC)</dt>
                  <dd>{formatUtcTimestamp(merchant.createdAtUtc)}</dd>
                </div>
                <div>
                  <dt className="text-muted">Last Updated (UTC)</dt>
                  <dd>{formatUtcTimestamp(merchant.updatedAtUtc)}</dd>
                </div>
              </dl>
            </Card>

            {paymentsLoading ? (
              <Card title="Merchant Payment Summary">
                <LoadingSpinner label="Loading merchant payments..." />
              </Card>
            ) : isAdmin && adminSummary ? (
              <>
                <div className="kpi-grid">
                  <div className="kpi-card">
                    <div className="kpi-card-header">
                      <span className="kpi-label">Total Payments</span>
                    </div>
                    <div className="kpi-value">{adminSummary.totalPayments}</div>
                    <div className="kpi-sublabel">Server-side lifetime count</div>
                  </div>
                  <div className="kpi-card">
                    <div className="kpi-card-header">
                      <span className="kpi-label">Successful Payments</span>
                    </div>
                    <div className="kpi-value" style={{ color: 'var(--success-text)' }}>
                      {adminSummary.successfulPayments}
                    </div>
                    <div className="kpi-sublabel">
                      Success rate:{' '}
                      {adminSummary.paymentSuccessRate !== null
                        ? `${adminSummary.paymentSuccessRate}%`
                        : '—'}
                    </div>
                  </div>
                  <div className="kpi-card">
                    <div className="kpi-card-header">
                      <span className="kpi-label">Failed Payments</span>
                    </div>
                    <div className="kpi-value" style={{ color: 'var(--danger-text)' }}>
                      {adminSummary.failedPayments}
                    </div>
                    <div className="kpi-sublabel">
                      Pending: {adminSummary.pendingPayments} · Cancelled:{' '}
                      {adminSummary.cancelledPayments}
                    </div>
                  </div>
                  <div className="kpi-card">
                    <div className="kpi-card-header">
                      <span className="kpi-label">Captured Volume</span>
                    </div>
                    <div className="kpi-value mono">
                      {adminSummary.volumeByCurrency.length > 0
                        ? adminSummary.volumeByCurrency
                            .map((v) => formatMinorUnits(v.capturedMinorUnits, v.currency))
                            .join(' · ')
                        : '0.00'}
                    </div>
                    <div className="kpi-sublabel">
                      {adminSummary.lastPaymentAtUtc
                        ? `Last payment: ${formatUtcTimestamp(adminSummary.lastPaymentAtUtc)}`
                        : 'No payments recorded'}
                    </div>
                  </div>
                  <div className="kpi-card">
                    <div className="kpi-card-header">
                      <span className="kpi-label">Total Refunds</span>
                    </div>
                    <div className="kpi-value">{adminSummary.totalRefunds}</div>
                    <div className="kpi-sublabel">
                      {adminSummary.refundsByCurrency.length > 0
                        ? adminSummary.refundsByCurrency
                            .map((r) => formatMinorUnits(r.succeededMinorUnits, r.currency))
                            .join(' · ') + ' refunded'
                        : '0.00 refunded'}
                    </div>
                  </div>
                </div>

                <Card title="Recent Merchant Transactions">
                  {adminRecentPayments.length === 0 ? (
                    <EmptyState
                      title="No transactions recorded"
                      description="No payments have been created for this merchant yet."
                      badgeText="Empty"
                    />
                  ) : (
                    <DataTableShell
                      columns={['Payment ID', 'Amount', 'Status', 'Provider', 'Created (UTC)']}
                    >
                      {adminRecentPayments.map((p) => (
                        <tr key={p.publicId}>
                          <td className="mono">
                            <Link to={`/admin/payments/${p.publicId}`}>{p.publicId}</Link>
                          </td>
                          <td className="mono">{formatMinorUnits(p.amount, p.currency)}</td>
                          <td>
                            <StatusBadge
                              label={p.status}
                              variant={getStatusBadgeVariant(p.status)}
                            />
                          </td>
                          <td>{p.provider}</td>
                          <td>{formatUtcTimestamp(p.createdAtUtc)}</td>
                        </tr>
                      ))}
                    </DataTableShell>
                  )}
                </Card>
              </>
            ) : (
              merchantScopedSummary && (
                <>
                  <div className="kpi-grid">
                    <div className="kpi-card">
                      <div className="kpi-card-header">
                        <span className="kpi-label">Total Payments</span>
                      </div>
                      <div className="kpi-value">
                        {merchantScopedSummary.totalPayments}
                        {merchantScopedSummary.paymentsHasMore ? '+' : ''}
                      </div>
                      <div className="kpi-sublabel">Merchant-scoped total</div>
                    </div>
                    <div className="kpi-card">
                      <div className="kpi-card-header">
                        <span className="kpi-label">Successful Payments</span>
                      </div>
                      <div className="kpi-value" style={{ color: 'var(--success-text)' }}>
                        {merchantScopedSummary.successfulPayments}
                      </div>
                      <div className="kpi-sublabel">Authorized / Captured / Refunded</div>
                    </div>
                    <div className="kpi-card">
                      <div className="kpi-card-header">
                        <span className="kpi-label">Failed Payments</span>
                      </div>
                      <div className="kpi-value" style={{ color: 'var(--danger-text)' }}>
                        {merchantScopedSummary.failedPayments}
                      </div>
                      <div className="kpi-sublabel">Terminal status = Failed</div>
                    </div>
                    <div className="kpi-card">
                      <div className="kpi-card-header">
                        <span className="kpi-label">Total Payment Volume</span>
                      </div>
                      <div className="kpi-value mono">
                        {merchantScopedSummary.volumeByCurrency.length > 0
                          ? merchantScopedSummary.volumeByCurrency
                              .map((v) => v.formattedCaptured)
                              .join(' · ')
                          : '0.00'}
                      </div>
                      <div className="kpi-sublabel">Captured gross volume</div>
                    </div>
                    <div className="kpi-card">
                      <div className="kpi-card-header">
                        <span className="kpi-label">Refunded Payments</span>
                      </div>
                      <div className="kpi-value">{merchantScopedSummary.refundedPaymentsCount}</div>
                      <div className="kpi-sublabel">Payments with refunds</div>
                    </div>
                  </div>

                  <Card title="Recent Merchant Transactions">
                    {merchantPayments.length === 0 ? (
                      <EmptyState
                        title="No transactions recorded"
                        description="No payments have been created for this merchant yet."
                        badgeText="Empty"
                      />
                    ) : (
                      <DataTableShell
                        columns={['Payment ID', 'Amount', 'Status', 'Created (UTC)']}
                      >
                        {merchantPayments.slice(0, 10).map((p) => (
                          <tr key={p.publicId}>
                            <td className="mono">{p.publicId}</td>
                            <td className="mono">{formatMinorUnits(p.amount, p.currency)}</td>
                            <td>
                              <StatusBadge
                                label={p.status}
                                variant={getStatusBadgeVariant(p.status)}
                              />
                            </td>
                            <td>{formatUtcTimestamp(p.createdAtUtc)}</td>
                          </tr>
                        ))}
                      </DataTableShell>
                    )}
                  </Card>
                </>
              )
            )}
          </>
        )
      )}

      {merchant && confirmAction && (
        <ConfirmDialog
          open
          title={confirmAction === 'activate' ? 'Activate Merchant' : 'Deactivate Merchant'}
          message={
            confirmAction === 'activate'
              ? `Activate '${merchant.name}' (${merchant.publicId})?`
              : `Deactivate '${merchant.name}' (${merchant.publicId})? Existing API credentials will stop authenticating.`
          }
          confirmLabel={confirmAction === 'activate' ? 'Activate' : 'Deactivate'}
          confirmDanger={confirmAction === 'deactivate'}
          loading={updatingStatus}
          onConfirm={() => void handleToggleStatus()}
          onCancel={() => setConfirmAction(null)}
        />
      )}
    </div>
  );
}

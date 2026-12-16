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
  MissingApiNotice,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { paymentService } from '../../services/paymentService';
import type { MerchantDto, PaymentDto } from '../../types/gateway';
import { computeDashboardSummary } from '../../utils/dashboardAnalytics';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

export function MerchantDetailsPage() {
  const { merchantId } = useParams<{ merchantId: string }>();
  const { isMerchant, merchantProfile, hasScope } = useAuth();
  const { notify } = useToast();

  const [merchant, setMerchant] = useState<MerchantDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [confirmAction, setConfirmAction] = useState<'activate' | 'deactivate' | null>(null);
  const [updatingStatus, setUpdatingStatus] = useState(false);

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
    if (!canQueryScopedPayments) {
      setMerchantPayments([]);
      return;
    }

    const controller = new AbortController();
    setPaymentsLoading(true);
    paymentService
      .listPayments({ pageSize: 100 }, controller.signal)
      .then((res) => {
        setMerchantPayments(res.items);
        setPaymentsHasMore(res.hasMore);
      })
      .catch(() => {
        // Non-fatal; cross-merchant notice remains visible
      })
      .finally(() => setPaymentsLoading(false));

    return () => controller.abort();
  }, [canQueryScopedPayments]);

  const paymentSummary = useMemo(
    () =>
      canQueryScopedPayments
        ? computeDashboardSummary(
            merchant ? [merchant] : null,
            false,
            merchantPayments,
            paymentsHasMore,
          )
        : null,
    [canQueryScopedPayments, merchant, merchantPayments, paymentsHasMore],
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

            {!canQueryScopedPayments ? (
              <MissingApiNotice
                title="Per-merchant payment summary & contact metadata unavailable via Admin API"
                description="Admin endpoints do not expose cross-merchant payment summaries, transaction lists, or contact metadata (Email/Phone/Address). Authenticate concurrently with a Merchant API Key belonging to this merchant to inspect its bounded payment metrics."
                missingEndpoints={[
                  'GET /api/v1/admin/merchants/{id}/payments/summary',
                  'GET /api/v1/admin/merchants/{id}/payments',
                ]}
              />
            ) : paymentsLoading ? (
              <Card title="Merchant Payment Summary">
                <LoadingSpinner label="Loading merchant payments..." />
              </Card>
            ) : (
              paymentSummary && (
                <>
                  <div className="kpi-grid">
                    <Card title="Total Payments">
                      <div className="metric-value">
                        {paymentSummary.totalPayments}
                        {paymentSummary.paymentsHasMore ? '+' : ''}
                      </div>
                    </Card>
                    <Card title="Successful Payments">
                      <div className="metric-value" style={{ color: 'var(--success-text)' }}>
                        {paymentSummary.successfulPayments}
                      </div>
                    </Card>
                    <Card title="Failed Payments">
                      <div className="metric-value" style={{ color: 'var(--danger-text)' }}>
                        {paymentSummary.failedPayments}
                      </div>
                    </Card>
                    <Card title="Total Payment Volume">
                      <div className="metric-value mono" style={{ fontSize: '1.1rem' }}>
                        {paymentSummary.volumeByCurrency.length > 0
                          ? paymentSummary.volumeByCurrency
                              .map((v) => v.formattedCaptured)
                              .join(' · ')
                          : '0.00'}
                      </div>
                    </Card>
                    <Card title="Refunded Payments">
                      <div className="metric-value">{paymentSummary.refundedPaymentsCount}</div>
                    </Card>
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

import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ArrowLeft, RefreshCw } from 'lucide-react';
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
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { refundService } from '../../services/refundService';
import type { AdminRefundDetailsDto, RefundDto } from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

export function RefundDetailsPage() {
  const { refundId } = useParams<{ refundId: string }>();
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();

  const [adminDetail, setAdminDetail] = useState<AdminRefundDetailsDto | null>(null);
  const [merchantRefund, setMerchantRefund] = useState<RefundDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const loadDetails = useCallback(
    async (signal?: AbortSignal) => {
      if (!refundId) return;
      setLoading(true);
      setError(null);

      try {
        if (isAdmin) {
          const detail = await refundService.getAdminRefundDetails(refundId, signal);
          setAdminDetail(detail);
          setMerchantRefund(null);
        } else if (isMerchant && hasScope('refunds:read')) {
          const refund = await refundService.getRefund(refundId, signal);
          setMerchantRefund(refund);
          setAdminDetail(null);
        }
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load refund details.');
        }
      } finally {
        setLoading(false);
      }
    },
    [refundId, isAdmin, isMerchant, hasScope],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDetails(controller.signal);
    return () => controller.abort();
  }, [loadDetails]);

  const refund = adminDetail ?? merchantRefund;
  const events = adminDetail?.events ?? [];

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title={refund ? `Refund ${refund.publicId}` : 'Refund Details'}
        subtitle="Inspect refund lifecycle status, original payment balance, idempotency, and audit events."
        actions={
          <div className="row-actions">
            <Link to="/admin/refunds" className="btn">
              <ArrowLeft size={14} />
              <span>Back to Refunds</span>
            </Link>
            <button type="button" className="btn" onClick={() => void loadDetails()} disabled={loading}>
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
          </div>
        }
      />

      {error && <ErrorBanner message={error} onRetry={() => void loadDetails()} />}

      {loading ? (
        <Card>
          <LoadingSpinner label="Loading refund details..." />
        </Card>
      ) : (
        refund && (
          <>
            <Card title="Refund & Payment Overview">
              <dl className="detail-grid">
                <div>
                  <dt className="text-muted">Refund ID</dt>
                  <dd className="mono">{refund.publicId}</dd>
                </div>
                <div>
                  <dt className="text-muted">Related Payment ID</dt>
                  <dd>
                    <Link to={`/admin/payments/${refund.paymentPublicId}`} className="mono">
                      {refund.paymentPublicId}
                    </Link>
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Merchant</dt>
                  <dd>
                    {adminDetail ? (
                      <Link to={`/admin/merchants/${adminDetail.merchantPublicId}`}>
                        {adminDetail.merchantName} ({adminDetail.merchantPublicId})
                      </Link>
                    ) : (
                      `${merchantProfile?.name ?? 'Merchant'} (${merchantProfile?.merchantPublicId ?? ''})`
                    )}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Refund Status</dt>
                  <dd>
                    <StatusBadge
                      label={refund.status}
                      variant={getStatusBadgeVariant(refund.status)}
                    />
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Refund Amount</dt>
                  <dd className="mono">
                    {formatMinorUnits(refund.amount, refund.currency)} ({refund.currency})
                  </dd>
                </div>
                {adminDetail && (
                  <>
                    <div>
                      <dt className="text-muted">Original Payment Amount</dt>
                      <dd className="mono">
                        {formatMinorUnits(adminDetail.originalPaymentAmount, refund.currency)}
                      </dd>
                    </div>
                    <div>
                      <dt className="text-muted">Payment Refunded / Remaining</dt>
                      <dd className="mono">
                        {formatMinorUnits(adminDetail.paymentRefundedAmount, refund.currency)} /{' '}
                        {formatMinorUnits(adminDetail.remainingRefundableAmount, refund.currency)}
                      </dd>
                    </div>
                  </>
                )}
                <div>
                  <dt className="text-muted">Reason</dt>
                  <dd>{refund.reason ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Merchant Reference</dt>
                  <dd>{refund.merchantReference ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Provider Refund Reference</dt>
                  <dd className="mono">{refund.providerReference ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Provider Status</dt>
                  <dd>
                    {refund.provider} ({refund.providerStatus ?? 'n/a'})
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Created (UTC)</dt>
                  <dd>{formatUtcTimestamp(refund.createdAtUtc)}</dd>
                </div>
                <div>
                  <dt className="text-muted">Updated (UTC)</dt>
                  <dd>{formatUtcTimestamp(refund.updatedAtUtc)}</dd>
                </div>
                <div>
                  <dt className="text-muted">Completed (UTC)</dt>
                  <dd>{formatUtcTimestamp(refund.completedAtUtc)}</dd>
                </div>
              </dl>

              {refund.failureCode && (
                <div style={{ marginTop: '14px' }}>
                  <ErrorBanner
                    title={`Provider failure: ${refund.failureCode}`}
                    message={refund.failureReason ?? 'No failure description returned.'}
                  />
                </div>
              )}
            </Card>

            {adminDetail && (
              <Card title="Idempotency Metadata (Safe Summary)">
                {!adminDetail.idempotency ? (
                  <p className="text-muted" style={{ margin: 0 }}>
                    No idempotency replay record linked to this refund.
                  </p>
                ) : (
                  <dl className="detail-grid">
                    <div>
                      <dt className="text-muted">Operation</dt>
                      <dd>{adminDetail.idempotency.operation}</dd>
                    </div>
                    <div>
                      <dt className="text-muted">Status</dt>
                      <dd>
                        <StatusBadge
                          label={adminDetail.idempotency.status}
                          variant={getStatusBadgeVariant(adminDetail.idempotency.status)}
                        />
                      </dd>
                    </div>
                    <div>
                      <dt className="text-muted">HTTP Replay Status</dt>
                      <dd className="mono">{adminDetail.idempotency.responseStatusCode ?? '—'}</dd>
                    </div>
                    <div>
                      <dt className="text-muted">Created (UTC)</dt>
                      <dd>{formatUtcTimestamp(adminDetail.idempotency.createdAtUtc)}</dd>
                    </div>
                    <div>
                      <dt className="text-muted">Expires (UTC)</dt>
                      <dd>{formatUtcTimestamp(adminDetail.idempotency.expiresAtUtc)}</dd>
                    </div>
                  </dl>
                )}
              </Card>
            )}

            {adminDetail && (
              <Card title={`Refund Events & Audit Trail (${events.length})`}>
                {events.length === 0 ? (
                  <EmptyState
                    title="No refund events recorded"
                    badgeText="0 events"
                    description="No outbox or audit events are linked to this refund."
                  />
                ) : (
                  <DataTableShell
                    columns={['Source', 'Event / Action', 'Outcome', 'Correlation ID', 'Occurred (UTC)']}
                  >
                    {events.map((evt, idx) => (
                      <tr key={`${evt.source}_${evt.occurredAtUtc}_${idx}`}>
                        <td>{evt.source}</td>
                        <td>
                          <code className="mono code-pill">{evt.eventType}</code>
                        </td>
                        <td>
                          <StatusBadge
                            label={evt.outcome}
                            variant={getStatusBadgeVariant(evt.outcome)}
                          />
                        </td>
                        <td className="mono">{evt.referenceId ?? '—'}</td>
                        <td>{formatUtcTimestamp(evt.occurredAtUtc)}</td>
                      </tr>
                    ))}
                  </DataTableShell>
                )}
              </Card>
            )}
          </>
        )
      )}
    </div>
  );
}

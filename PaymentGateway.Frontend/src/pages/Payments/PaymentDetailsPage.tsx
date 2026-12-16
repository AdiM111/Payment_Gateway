import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ArrowLeft, CreditCard, RefreshCw } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { RazorpayCheckoutModal } from '../../components/payments/RazorpayCheckoutModal';
import { useAuth } from '../../contexts/AuthContext';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { paymentService } from '../../services/paymentService';
import { refundService } from '../../services/refundService';
import type { AdminPaymentDetailsDto, PaymentDto, RefundDto } from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

export function PaymentDetailsPage() {
  const { paymentId } = useParams<{ paymentId: string }>();
  const { isAdmin, isMerchant, merchantProfile, hasScope } = useAuth();

  const [adminDetail, setAdminDetail] = useState<AdminPaymentDetailsDto | null>(null);
  const [merchantPayment, setMerchantPayment] = useState<PaymentDto | null>(null);
  const [merchantRefunds, setMerchantRefunds] = useState<RefundDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [checkoutOpen, setCheckoutOpen] = useState(false);

  const canCompleteRazorpayCheckout =
    !isAdmin &&
    isMerchant &&
    hasScope('payments:write') &&
    merchantPayment?.status === 'RequiresAction' &&
    merchantPayment?.checkout?.provider === 'razorpay';

  const loadDetails = useCallback(
    async (signal?: AbortSignal) => {
      if (!paymentId) return;
      setLoading(true);
      setError(null);

      try {
        if (isAdmin) {
          const detail = await paymentService.getAdminPaymentDetails(paymentId, signal);
          setAdminDetail(detail);
          setMerchantPayment(null);
        } else if (isMerchant && hasScope('payments:read')) {
          const payment = await paymentService.getPayment(paymentId, signal);
          setMerchantPayment(payment);
          setAdminDetail(null);

          if (hasScope('refunds:read')) {
            const refundPage = await refundService.listPaymentRefunds(paymentId, 50, null, signal);
            setMerchantRefunds(refundPage.items);
          } else {
            setMerchantRefunds([]);
          }
        }
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load payment details.');
        }
      } finally {
        setLoading(false);
      }
    },
    [paymentId, isAdmin, isMerchant, hasScope],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDetails(controller.signal);
    return () => controller.abort();
  }, [loadDetails]);

  const payment = adminDetail ?? merchantPayment;
  const refunds = adminDetail ? adminDetail.refunds : merchantRefunds;
  const attempts = payment?.attempts ?? [];
  const events = adminDetail?.events ?? [];

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title={payment ? `Payment ${payment.publicId}` : 'Payment Details'}
        subtitle="Read-only inspection of payment lifecycle, provider references, refunds, and events."
        actions={
          <div className="row-actions">
            <Link to="/admin/payments" className="btn">
              <ArrowLeft size={14} />
              <span>Back to Payments</span>
            </Link>
            <button type="button" className="btn" onClick={() => void loadDetails()} disabled={loading}>
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
            {canCompleteRazorpayCheckout && (
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => setCheckoutOpen(true)}
              >
                <CreditCard size={14} />
                <span>Complete Razorpay Checkout</span>
              </button>
            )}
          </div>
        }
      />

      {error && <ErrorBanner message={error} onRetry={() => void loadDetails()} />}

      {loading ? (
        <Card>
          <LoadingSpinner label="Loading payment details..." />
        </Card>
      ) : (
        payment && (
          <>
            <Card title="Payment & Merchant Overview">
              <dl className="detail-grid">
                <div>
                  <dt className="text-muted">Payment ID</dt>
                  <dd className="mono">{payment.publicId}</dd>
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
                  <dt className="text-muted">Payment Status</dt>
                  <dd>
                    <StatusBadge
                      label={payment.status}
                      variant={getStatusBadgeVariant(payment.status)}
                    />
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Amount &amp; Currency</dt>
                  <dd className="mono">
                    {formatMinorUnits(payment.amount, payment.currency)} ({payment.currency})
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Captured / Refunded</dt>
                  <dd className="mono">
                    {formatMinorUnits(payment.capturedAmount, payment.currency)} /{' '}
                    {formatMinorUnits(payment.refundedAmount, payment.currency)}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Merchant Reference</dt>
                  <dd>{payment.merchantReference ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Provider &amp; Provider Status</dt>
                  <dd>
                    {payment.provider} ({payment.providerStatus ?? 'n/a'})
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Provider Reference</dt>
                  <dd className="mono">{payment.providerReference ?? '—'}</dd>
                </div>
                <div>
                  <dt className="text-muted">Created Date (UTC)</dt>
                  <dd>{formatUtcTimestamp(payment.createdAtUtc)}</dd>
                </div>
                <div>
                  <dt className="text-muted">Updated Date (UTC)</dt>
                  <dd>
                    {formatUtcTimestamp(
                      adminDetail?.updatedAtUtc ??
                        payment.capturedAtUtc ??
                        payment.authorizedAtUtc ??
                        payment.cancelledAtUtc ??
                        payment.failedAtUtc,
                    )}
                  </dd>
                </div>
              </dl>

              {payment.failureCode && (
                <div style={{ marginTop: '14px' }}>
                  <ErrorBanner
                    title={`Failure: ${payment.failureCode}`}
                    message={payment.failureReason ?? 'No failure description returned.'}
                  />
                </div>
              )}
            </Card>

            {adminDetail && (
              <Card title="Idempotency Metadata (Safe Summary)">
                {!adminDetail.idempotency ? (
                  <p className="text-muted" style={{ margin: 0 }}>
                    No matching idempotency replay record linked to this payment.
                  </p>
                ) : (
                  <dl className="detail-grid">
                    <div>
                      <dt className="text-muted">Operation</dt>
                      <dd>{adminDetail.idempotency.operation}</dd>
                    </div>
                    <div>
                      <dt className="text-muted">Idempotency Status</dt>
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

            <Card title={`Related Refunds (${refunds.length})`}>
              {refunds.length === 0 ? (
                <EmptyState
                  title="No refunds recorded"
                  badgeText="0 refunds"
                  description="No refund records are associated with this payment."
                />
              ) : (
                <DataTableShell
                  columns={['Refund ID', 'Amount', 'Status', 'Reason', 'Provider Ref', 'Created (UTC)']}
                >
                  {refunds.map((r) => (
                    <tr key={r.publicId}>
                      <td className="mono">{r.publicId}</td>
                      <td className="mono">{formatMinorUnits(r.amount, r.currency)}</td>
                      <td>
                        <StatusBadge label={r.status} variant={getStatusBadgeVariant(r.status)} />
                      </td>
                      <td>{r.reason ?? '—'}</td>
                      <td className="mono">{r.providerReference ?? '—'}</td>
                      <td>{formatUtcTimestamp(r.createdAtUtc)}</td>
                    </tr>
                  ))}
                </DataTableShell>
              )}
            </Card>

            <Card title={`Transaction Attempts (${attempts.length})`}>
              {attempts.length === 0 ? (
                <EmptyState
                  title="No provider attempts"
                  badgeText="0 attempts"
                  description="No provider attempts recorded."
                />
              ) : (
                <DataTableShell
                  columns={['Transaction Ref', '#', 'Operation', 'Status', 'Provider Ref', 'Started (UTC)', 'Completed (UTC)']}
                >
                  {attempts.map((a) => (
                    <tr key={a.publicId}>
                      <td className="mono">{a.publicId}</td>
                      <td className="mono">{a.attemptNumber}</td>
                      <td>{a.operation}</td>
                      <td>
                        <StatusBadge label={a.status} variant={getStatusBadgeVariant(a.status)} />
                      </td>
                      <td className="mono">{a.providerReference ?? '—'}</td>
                      <td>{formatUtcTimestamp(a.startedAtUtc)}</td>
                      <td>{formatUtcTimestamp(a.completedAtUtc)}</td>
                    </tr>
                  ))}
                </DataTableShell>
              )}
            </Card>

            {adminDetail && (
              <Card title={`Payment Event History (${events.length})`}>
                {events.length === 0 ? (
                  <EmptyState
                    title="No outbox or provider events recorded"
                    badgeText="0 events"
                    description="No outbox or inbound webhook events are linked to this payment."
                  />
                ) : (
                  <DataTableShell
                    columns={['Source', 'Event Type', 'Outcome / Status', 'Reference ID', 'Occurred (UTC)']}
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

      {checkoutOpen && merchantPayment && (
        <RazorpayCheckoutModal
          payment={merchantPayment}
          onClose={() => setCheckoutOpen(false)}
          onUpdated={(updated) => {
            setMerchantPayment(updated);
            void loadDetails();
          }}
        />
      )}
    </div>
  );
}

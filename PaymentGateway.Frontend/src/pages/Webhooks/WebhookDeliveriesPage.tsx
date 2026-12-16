import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { ArrowLeft, Eye, RefreshCw, RotateCw } from 'lucide-react';
import {
  Card,
  ConfirmDialog,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { webhookService } from '../../services/webhookService';
import {
  WEBHOOK_EVENT_TYPES,
  type AdminWebhookDeliveryDetailsDto,
  type AdminWebhookDeliverySummaryDto,
  type MerchantDto,
} from '../../types/gateway';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';

interface DeliveryFilterState {
  search: string;
  status: string;
  eventType: string;
  merchantId: string;
  endpointId: string;
  fromUtc: string;
  toUtc: string;
}

export function WebhookDeliveriesPage() {
  const { isAdmin } = useAuth();
  const { notify } = useToast();
  const [searchParams] = useSearchParams();

  const initialEndpointId = searchParams.get('endpointId') ?? '';

  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [deliveries, setDeliveries] = useState<AdminWebhookDeliverySummaryDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [draftFilters, setDraftFilters] = useState<DeliveryFilterState>({
    search: '',
    status: '',
    eventType: '',
    merchantId: '',
    endpointId: initialEndpointId,
    fromUtc: '',
    toUtc: '',
  });
  const [appliedFilters, setAppliedFilters] = useState<DeliveryFilterState>(draftFilters);

  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  // Delivery detail inspection modal
  const [detailTarget, setDetailTarget] = useState<AdminWebhookDeliveryDetailsDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);

  // Manual retry confirmation
  const [retryTarget, setRetryTarget] = useState<AdminWebhookDeliverySummaryDto | null>(null);
  const [retrying, setRetrying] = useState(false);

  useEffect(() => {
    if (!isAdmin) return;
    const controller = new AbortController();
    merchantService
      .listMerchants(100, null, controller.signal)
      .then((res) => setMerchants(res.items))
      .catch(() => {});
    return () => controller.abort();
  }, [isAdmin]);

  const loadDeliveries = useCallback(
    async (cursor: string | null, filters: DeliveryFilterState, signal?: AbortSignal) => {
      if (!isAdmin) return;
      setLoading(true);
      setError(null);
      try {
        const res = await webhookService.listAdminDeliveries(
          {
            pageSize: 25,
            cursor,
            search: filters.search.trim() || undefined,
            status: filters.status || undefined,
            eventType: filters.eventType || undefined,
            merchantId: filters.merchantId || undefined,
            endpointId: filters.endpointId.trim() || undefined,
            fromUtc: filters.fromUtc ? new Date(filters.fromUtc).toISOString() : undefined,
            toUtc: filters.toUtc ? new Date(filters.toUtc).toISOString() : undefined,
          },
          signal,
        );
        setDeliveries(res.items);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load webhook deliveries.');
        }
      } finally {
        setLoading(false);
      }
    },
    [isAdmin],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDeliveries(currentCursor, appliedFilters, controller.signal);
    return () => controller.abort();
  }, [loadDeliveries, currentCursor, appliedFilters]);

  const openDeliveryDetails = async (deliveryId: string) => {
    setDetailLoading(true);
    try {
      const dto = await webhookService.getAdminDeliveryDetails(deliveryId);
      setDetailTarget(dto);
    } catch (err) {
      notify(
        'error',
        'Failed to load delivery details',
        err instanceof Error ? err.message : 'Request failed.',
      );
    } finally {
      setDetailLoading(false);
    }
  };

  const handleConfirmRetry = async () => {
    if (!retryTarget) return;
    setRetrying(true);
    try {
      const result = await webhookService.retryAdminDelivery(retryTarget.deliveryId);
      notify(
        result.status === 'Succeeded' ? 'success' : 'warning',
        `Retry result: ${result.status}`,
        `HTTP ${result.lastResponseStatusCode ?? 'ERR'} · Attempt ${result.attemptCount}/${result.maxAttempts}`,
      );
      setRetryTarget(null);
      await loadDeliveries(currentCursor, appliedFilters);
      if (detailTarget?.deliveryId === result.deliveryId) {
        await openDeliveryDetails(result.deliveryId);
      }
    } catch (err) {
      notify(
        'error',
        'Retry rejected',
        err instanceof Error ? err.message : 'Unable to execute webhook retry.',
      );
      setRetryTarget(null);
    } finally {
      setRetrying(false);
    }
  };

  const handleApply = (e: FormEvent) => {
    e.preventDefault();
    setCursorHistory([null]);
    setCurrentCursor(null);
    setAppliedFilters({ ...draftFilters });
  };

  const handleReset = () => {
    const empty: DeliveryFilterState = {
      search: '',
      status: '',
      eventType: '',
      merchantId: '',
      endpointId: '',
      fromUtc: '',
      toUtc: '',
    };
    setDraftFilters(empty);
    setAppliedFilters(empty);
    setCursorHistory([null]);
    setCurrentCursor(null);
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Webhook Deliveries"
        subtitle="Cross-merchant outbound webhook delivery logs, sanitized diagnostics, and eligible manual retries."
        actions={
          <div className="row-actions">
            <Link to="/admin/webhooks" className="btn">
              <ArrowLeft size={14} />
              <span>Endpoints List</span>
            </Link>
            <button
              type="button"
              className="btn"
              onClick={() => void loadDeliveries(currentCursor, appliedFilters)}
              disabled={loading}
            >
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
          </div>
        }
      />

      <Card title="Filter Deliveries">
        <form className="toolbar" onSubmit={handleApply}>
          <input
            type="search"
            className="input-control"
            placeholder="Search delivery ID, endpoint, URL, or merchant..."
            aria-label="Search deliveries"
            value={draftFilters.search}
            onChange={(e) => setDraftFilters({ ...draftFilters, search: e.target.value })}
          />

          <select
            className="input-control"
            aria-label="Filter deliveries by status"
            value={draftFilters.status}
            onChange={(e) => setDraftFilters({ ...draftFilters, status: e.target.value })}
          >
            <option value="">All statuses</option>
            <option value="Pending">Pending</option>
            <option value="Processing">Processing</option>
            <option value="Succeeded">Succeeded</option>
            <option value="Retrying">Retrying</option>
            <option value="Failed">Failed</option>
            <option value="DeadLettered">DeadLettered</option>
          </select>

          <select
            className="input-control"
            aria-label="Filter deliveries by event type"
            value={draftFilters.eventType}
            onChange={(e) => setDraftFilters({ ...draftFilters, eventType: e.target.value })}
          >
            <option value="">All event types</option>
            {WEBHOOK_EVENT_TYPES.filter((evt) => evt !== '*').map((evt) => (
              <option key={evt} value={evt}>
                {evt}
              </option>
            ))}
          </select>

          <select
            className="input-control"
            aria-label="Filter deliveries by merchant"
            value={draftFilters.merchantId}
            onChange={(e) => setDraftFilters({ ...draftFilters, merchantId: e.target.value })}
          >
            <option value="">All merchants</option>
            {merchants.map((m) => (
              <option key={m.publicId} value={m.publicId}>
                {m.name} ({m.publicId})
              </option>
            ))}
          </select>

          <input
            type="datetime-local"
            className="input-control"
            aria-label="Deliveries from UTC"
            value={draftFilters.fromUtc}
            onChange={(e) => setDraftFilters({ ...draftFilters, fromUtc: e.target.value })}
          />

          <input
            type="datetime-local"
            className="input-control"
            aria-label="Deliveries to UTC"
            value={draftFilters.toUtc}
            onChange={(e) => setDraftFilters({ ...draftFilters, toUtc: e.target.value })}
          />

          <button type="submit" className="btn btn-primary">
            Apply
          </button>
          <button type="button" className="btn" onClick={handleReset}>
            Reset
          </button>
        </form>
      </Card>

      {error && (
        <ErrorBanner
          message={error}
          onRetry={() => void loadDeliveries(currentCursor, appliedFilters)}
        />
      )}

      <Card title="Outbound Webhook Deliveries">
        {loading ? (
          <div className="stack-form" aria-busy="true" aria-label="Loading webhook deliveries">
            {Array.from({ length: 4 }).map((_, idx) => (
              <div key={idx} className="skeleton-card">
                <div className="skeleton-line skeleton-medium" />
                <div className="skeleton-line skeleton-short" />
              </div>
            ))}
          </div>
        ) : deliveries.length === 0 ? (
          <EmptyState
            title="No webhook deliveries found"
            badgeText="0 deliveries"
            description="No webhook delivery attempts matched your search or filters."
          />
        ) : (
          <>
            <DataTableShell
              columns={[
                'Delivery ID',
                'Merchant Name',
                'Endpoint URL',
                'Event Type',
                'Status',
                'HTTP Code',
                'Attempts',
                'Created (UTC)',
                'Last Attempt (UTC)',
                'Actions',
              ]}
            >
              {deliveries.map((d) => (
                <tr key={d.deliveryId}>
                  <td className="mono">{d.deliveryId}</td>
                  <td>
                    <Link to={`/admin/merchants/${d.merchantPublicId}`}>{d.merchantName}</Link>
                  </td>
                  <td className="mono" style={{ maxWidth: '220px', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                    <Link to={`/admin/webhooks/${d.endpointPublicId}`}>{d.endpointUrl}</Link>
                  </td>
                  <td>
                    <code className="mono code-pill">{d.eventType}</code>
                  </td>
                  <td>
                    <StatusBadge label={d.status} variant={getStatusBadgeVariant(d.status)} />
                  </td>
                  <td className="mono">{d.lastResponseStatusCode ?? '—'}</td>
                  <td className="mono">
                    {d.attemptCount}/{d.maxAttempts}
                  </td>
                  <td>{formatUtcTimestamp(d.createdAtUtc)}</td>
                  <td>{formatUtcTimestamp(d.lastAttemptAtUtc)}</td>
                  <td>
                    <div className="row-actions">
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => void openDeliveryDetails(d.deliveryId)}
                      >
                        <Eye size={13} />
                        <span>Details</span>
                      </button>
                      {d.canRetry && (
                        <button
                          type="button"
                          className="btn btn-sm btn-primary"
                          disabled={retrying}
                          onClick={() => setRetryTarget(d)}
                        >
                          <RotateCw size={13} />
                          <span>Retry</span>
                        </button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </DataTableShell>

            <div className="pagination-bar">
              <button
                type="button"
                className="btn btn-sm"
                disabled={cursorHistory.length <= 1 || loading}
                onClick={() => {
                  const updated = cursorHistory.slice(0, -1);
                  setCursorHistory(updated);
                  setCurrentCursor(updated[updated.length - 1] ?? null);
                }}
              >
                Previous
              </button>
              <span className="text-muted">
                Page {cursorHistory.length} · Showing {deliveries.length} delivery record(s)
              </span>
              <button
                type="button"
                className="btn btn-sm"
                disabled={!hasMore || !nextCursor || loading}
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

      {/* Delivery Details Modal */}
      <Modal
        open={Boolean(detailTarget) || detailLoading}
        title={detailTarget ? `Delivery ${detailTarget.deliveryId}` : 'Loading Delivery...'}
        onClose={() => setDetailTarget(null)}
      >
        {detailLoading ? (
          <LoadingSpinner label="Loading delivery diagnostics..." />
        ) : (
          detailTarget && (
            <div className="stack-form">
              <div className="detail-grid">
                <div>
                  <span className="text-muted">Delivery ID</span>
                  <div className="mono">{detailTarget.deliveryId}</div>
                </div>
                <div>
                  <span className="text-muted">Event ID</span>
                  <div className="mono">{detailTarget.eventId}</div>
                </div>
                <div>
                  <span className="text-muted">Event Type</span>
                  <div>
                    <code className="mono code-pill">{detailTarget.eventType}</code>
                  </div>
                </div>
                <div>
                  <span className="text-muted">Delivery Status</span>
                  <div>
                    <StatusBadge
                      label={detailTarget.status}
                      variant={getStatusBadgeVariant(detailTarget.status)}
                    />
                  </div>
                </div>
                <div>
                  <span className="text-muted">Endpoint URL</span>
                  <div className="mono" style={{ wordBreak: 'break-all' }}>
                    {detailTarget.endpointUrl}
                  </div>
                </div>
                <div>
                  <span className="text-muted">HTTP Code / Class</span>
                  <div className="mono">
                    {detailTarget.lastResponseStatusCode ?? '—'} ({detailTarget.responseClass ?? 'n/a'})
                  </div>
                </div>
                <div>
                  <span className="text-muted">Attempt Count</span>
                  <div className="mono">
                    {detailTarget.attemptCount} / {detailTarget.maxAttempts}
                  </div>
                </div>
                <div>
                  <span className="text-muted">Next Retry (UTC)</span>
                  <div>{formatUtcTimestamp(detailTarget.nextAttemptAtUtc)}</div>
                </div>
                <div>
                  <span className="text-muted">Last Attempt (UTC)</span>
                  <div>{formatUtcTimestamp(detailTarget.lastAttemptAtUtc)}</div>
                </div>
                <div>
                  <span className="text-muted">Delivered At (UTC)</span>
                  <div>{formatUtcTimestamp(detailTarget.deliveredAtUtc)}</div>
                </div>
              </div>

              {detailTarget.sanitizedError && (
                <ErrorBanner
                  title="Sanitized Response / Error Summary"
                  message={detailTarget.sanitizedError}
                />
              )}

              <div>
                <h3 className="card-title" style={{ marginBottom: '8px' }}>
                  Retry &amp; Audit History ({detailTarget.auditHistory.length})
                </h3>
                {detailTarget.auditHistory.length === 0 ? (
                  <p className="text-muted" style={{ margin: 0 }}>
                    No manual retry audit records for this delivery.
                  </p>
                ) : (
                  <DataTableShell columns={['Actor', 'Action', 'Outcome', 'Occurred (UTC)']}>
                    {detailTarget.auditHistory.map((evt, idx) => (
                      <tr key={`${evt.occurredAtUtc}_${idx}`}>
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
                        <td>{formatUtcTimestamp(evt.occurredAtUtc)}</td>
                      </tr>
                    ))}
                  </DataTableShell>
                )}
              </div>
            </div>
          )
        )}
      </Modal>

      {retryTarget && (
        <ConfirmDialog
          open
          title="Confirm Webhook Retry"
          message={`Send manual retry for delivery ${retryTarget.deliveryId} (${retryTarget.eventType}) to ${retryTarget.endpointUrl}?`}
          confirmLabel="Confirm Retry"
          loading={retrying}
          onConfirm={() => void handleConfirmRetry()}
          onCancel={() => !retrying && setRetryTarget(null)}
        />
      )}
    </div>
  );
}

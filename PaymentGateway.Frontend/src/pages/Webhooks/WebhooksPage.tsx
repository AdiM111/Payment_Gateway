import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import {
  Copy,
  Eye,
  KeyRound,
  ListChecks,
  Pencil,
  Plus,
  Power,
  RefreshCw,
  RotateCw,
  ShieldCheck,
} from 'lucide-react';
import {
  Card,
  ConfirmDialog,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import { webhookService } from '../../services/webhookService';
import {
  WEBHOOK_EVENT_TYPES,
  type AdminWebhookEndpointSummaryDto,
  type MerchantDto,
  type MerchantWebhookEndpointDto,
  type WebhookDeliveryDto,
} from '../../types/gateway';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';

interface AdminEndpointFilterState {
  search: string;
  merchantId: string;
  status: string;
  sortDirection: 'asc' | 'desc';
}

const INITIAL_ENDPOINT_FILTERS: AdminEndpointFilterState = {
  search: '',
  merchantId: '',
  status: '',
  sortDirection: 'desc',
};

type PendingMerchantAction =
  | { kind: 'activate' | 'deactivate' | 'rotate'; endpoint: MerchantWebhookEndpointDto }
  | null;

export function WebhooksPage() {
  const { isAdmin, isMerchant, hasScope } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();

  const canAccessAdmin = isAdmin;
  const canReadMerchant = !isAdmin && isMerchant && hasScope('webhooks:read');
  const canWriteMerchant = !isAdmin && isMerchant && hasScope('webhooks:write');

  // Admin state
  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [adminEndpoints, setAdminEndpoints] = useState<AdminWebhookEndpointSummaryDto[]>([]);
  const [draftFilters, setDraftFilters] = useState<AdminEndpointFilterState>(INITIAL_ENDPOINT_FILTERS);
  const [appliedFilters, setAppliedFilters] = useState<AdminEndpointFilterState>(INITIAL_ENDPOINT_FILTERS);
  const [adminToggleTarget, setAdminToggleTarget] = useState<{
    endpoint: AdminWebhookEndpointSummaryDto;
    activate: boolean;
  } | null>(null);
  const [adminEditTarget, setAdminEditTarget] = useState<AdminWebhookEndpointSummaryDto | null>(null);

  // Merchant-only fallback state
  const [merchantEndpoints, setMerchantEndpoints] = useState<MerchantWebhookEndpointDto[]>([]);
  const [merchantDeliveries, setMerchantDeliveries] = useState<WebhookDeliveryDto[]>([]);
  const [createOpen, setCreateOpen] = useState(false);
  const [urlInput, setUrlInput] = useState('');
  const [selectedEvents, setSelectedEvents] = useState<string[]>([
    'payment.captured',
    'payment.failed',
    'refund.succeeded',
  ]);
  const [formError, setFormError] = useState<string | null>(null);
  const [oneTimeSecret, setOneTimeSecret] = useState<{ endpointId: string; secret: string } | null>(null);
  const [pendingMerchantAction, setPendingMerchantAction] = useState<PendingMerchantAction>(null);

  // Shared pagination & loading
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [cursorHistory, setCursorHistory] = useState<(string | null)[]>([null]);
  const [currentCursor, setCurrentCursor] = useState<string | null>(null);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);
  const [submitting, setSubmitting] = useState(false);

  // Load merchants for Admin dropdown
  useEffect(() => {
    if (!canAccessAdmin) return;
    const controller = new AbortController();
    merchantService
      .listMerchants(100, null, controller.signal)
      .then((res) => setMerchants(res.items))
      .catch(() => {});
    return () => controller.abort();
  }, [canAccessAdmin]);

  const loadAdminEndpoints = useCallback(
    async (cursor: string | null, filters: AdminEndpointFilterState, signal?: AbortSignal) => {
      if (!canAccessAdmin) return;
      setLoading(true);
      setError(null);
      try {
        const res = await webhookService.listAdminEndpoints(
          {
            pageSize: 20,
            cursor,
            search: filters.search.trim() || undefined,
            merchantId: filters.merchantId || undefined,
            status: filters.status || undefined,
            sortDirection: filters.sortDirection,
          },
          signal,
        );
        setAdminEndpoints(res.items);
        setNextCursor(res.nextCursor);
        setHasMore(res.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load webhook endpoints.');
        }
      } finally {
        setLoading(false);
      }
    },
    [canAccessAdmin],
  );

  useEffect(() => {
    if (!canAccessAdmin) return;
    const controller = new AbortController();
    void loadAdminEndpoints(currentCursor, appliedFilters, controller.signal);
    return () => controller.abort();
  }, [canAccessAdmin, loadAdminEndpoints, currentCursor, appliedFilters]);

  const loadMerchantData = useCallback(
    async (cursor: string | null, signal?: AbortSignal) => {
      if (!canReadMerchant) return;
      setLoading(true);
      setError(null);
      try {
        const [epList, delivPage] = await Promise.all([
          webhookService.listEndpoints(signal),
          webhookService.listDeliveries(20, cursor, signal),
        ]);
        setMerchantEndpoints(epList);
        setMerchantDeliveries(delivPage.items);
        setNextCursor(delivPage.nextCursor);
        setHasMore(delivPage.hasMore);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Failed to load webhook configuration.');
        }
      } finally {
        setLoading(false);
      }
    },
    [canReadMerchant],
  );

  useEffect(() => {
    if (!canReadMerchant) return;
    const controller = new AbortController();
    void loadMerchantData(currentCursor, controller.signal);
    return () => controller.abort();
  }, [canReadMerchant, loadMerchantData, currentCursor]);

  const toggleEvent = (evt: string) => {
    setSelectedEvents((prev) =>
      prev.includes(evt) ? prev.filter((x) => x !== evt) : [...prev, evt],
    );
  };

  const handleAdminConfirmToggle = async () => {
    if (!adminToggleTarget) return;
    setSubmitting(true);
    try {
      if (adminToggleTarget.activate) {
        await webhookService.activateAdminEndpoint(adminToggleTarget.endpoint.publicId);
        notify('success', 'Endpoint activated', `${adminToggleTarget.endpoint.publicId} is active.`);
      } else {
        await webhookService.deactivateAdminEndpoint(adminToggleTarget.endpoint.publicId);
        notify('warning', 'Endpoint deactivated', `${adminToggleTarget.endpoint.publicId} disabled.`);
      }
      setAdminToggleTarget(null);
      await loadAdminEndpoints(currentCursor, appliedFilters);
    } catch (err) {
      notify('error', 'Update failed', err instanceof Error ? err.message : 'Operation failed.');
    } finally {
      setSubmitting(false);
    }
  };

  const handleAdminEditSubmit = async (e: FormEvent) => {
    e.preventDefault();
    if (!adminEditTarget) return;
    setFormError(null);

    const trimmedUrl = urlInput.trim();
    if (!trimmedUrl.startsWith('https://') && !trimmedUrl.startsWith('http://')) {
      setFormError('Webhook URL must be a valid HTTP/HTTPS URI.');
      return;
    }
    if (selectedEvents.length === 0) {
      setFormError('Select at least one subscribed event type.');
      return;
    }

    setSubmitting(true);
    try {
      await webhookService.updateAdminEndpoint(adminEditTarget.publicId, {
        url: trimmedUrl,
        subscribedEvents: selectedEvents,
      });
      notify('success', 'Endpoint updated', `${adminEditTarget.publicId} saved.`);
      setAdminEditTarget(null);
      await loadAdminEndpoints(currentCursor, appliedFilters);
    } catch (err) {
      setFormError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Update failed.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  const handleMerchantCreateEndpoint = async (e: FormEvent) => {
    e.preventDefault();
    setFormError(null);
    const trimmedUrl = urlInput.trim();
    if (!trimmedUrl.startsWith('https://') && !trimmedUrl.startsWith('http://')) {
      setFormError('Endpoint URL must be a valid HTTP/HTTPS URL.');
      return;
    }
    if (selectedEvents.length === 0) {
      setFormError('Select at least one subscribed event type.');
      return;
    }

    setSubmitting(true);
    try {
      const created = await webhookService.createEndpoint({
        url: trimmedUrl,
        subscribedEvents: selectedEvents,
      });
      setOneTimeSecret({ endpointId: created.endpoint.publicId, secret: created.signingSecret });
      notify('success', 'Webhook endpoint added', 'Copy the signing secret shown once below.');
      setCreateOpen(false);
      setUrlInput('');
      await loadMerchantData(currentCursor);
    } catch (err) {
      setFormError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Failed to register webhook endpoint.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  const handleMerchantConfirmAction = async () => {
    if (!pendingMerchantAction) return;
    setSubmitting(true);
    try {
      if (pendingMerchantAction.kind === 'activate') {
        await webhookService.activateEndpoint(pendingMerchantAction.endpoint.publicId);
        notify('success', 'Endpoint activated', `${pendingMerchantAction.endpoint.publicId} active.`);
      } else if (pendingMerchantAction.kind === 'deactivate') {
        await webhookService.deactivateEndpoint(pendingMerchantAction.endpoint.publicId);
        notify('warning', 'Endpoint deactivated', `${pendingMerchantAction.endpoint.publicId} disabled.`);
      } else {
        const rotated = await webhookService.rotateSecret(pendingMerchantAction.endpoint.publicId);
        setOneTimeSecret({
          endpointId: rotated.endpointPublicId,
          secret: rotated.newSigningSecret,
        });
        notify('success', 'Signing secret rotated', 'Copy the new signing secret shown once below.');
      }
      setPendingMerchantAction(null);
      await loadMerchantData(currentCursor);
    } catch (err) {
      notify('error', 'Action failed', err instanceof Error ? err.message : 'Request rejected.');
    } finally {
      setSubmitting(false);
    }
  };

  const handleMerchantRetryDelivery = async (deliveryId: string) => {
    setSubmitting(true);
    try {
      const result = await webhookService.retryDelivery(deliveryId);
      notify(
        result.status === 'Succeeded' ? 'success' : 'warning',
        `Retry outcome: ${result.status}`,
        `HTTP ${result.lastResponseStatusCode ?? 'ERR'}`,
      );
      await loadMerchantData(currentCursor);
    } catch (err) {
      notify('error', 'Retry failed', err instanceof Error ? err.message : 'Could not retry.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Webhooks"
        subtitle={
          canAccessAdmin
            ? 'Cross-merchant webhook endpoint configuration, SSRF-enforced updates, and outbound delivery logs.'
            : 'Manage merchant webhook endpoints, signing secrets, and delivery retries.'
        }
        actions={
          <div className="row-actions">
            <button
              type="button"
              className="btn"
              onClick={() =>
                canAccessAdmin
                  ? void loadAdminEndpoints(currentCursor, appliedFilters)
                  : void loadMerchantData(currentCursor)
              }
              disabled={loading}
            >
              <RefreshCw size={15} />
              <span>Refresh</span>
            </button>
            {canAccessAdmin && (
              <Link to="/admin/webhooks/deliveries" className="btn btn-primary">
                <ListChecks size={15} />
                <span>View All Deliveries</span>
              </Link>
            )}
            {canWriteMerchant && (
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => {
                  setFormError(null);
                  setUrlInput('');
                  setCreateOpen(true);
                }}
              >
                <Plus size={15} />
                <span>Add Endpoint</span>
              </button>
            )}
          </div>
        }
      />

      {canAccessAdmin && (
        <>
          <Card title="Search & Filter Webhook Endpoints">
            <form
              className="toolbar"
              onSubmit={(e) => {
                e.preventDefault();
                setCursorHistory([null]);
                setCurrentCursor(null);
                setAppliedFilters({ ...draftFilters });
              }}
            >
              <input
                type="search"
                className="input-control"
                placeholder="Search endpoint ID, URL, or merchant..."
                aria-label="Search endpoints"
                value={draftFilters.search}
                onChange={(e) => setDraftFilters({ ...draftFilters, search: e.target.value })}
              />

              <select
                className="input-control"
                aria-label="Filter endpoints by merchant"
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

              <select
                className="input-control"
                aria-label="Filter endpoints by status"
                value={draftFilters.status}
                onChange={(e) => setDraftFilters({ ...draftFilters, status: e.target.value })}
              >
                <option value="">All statuses</option>
                <option value="Active">Active</option>
                <option value="Paused">Paused</option>
                <option value="Disabled">Disabled</option>
              </select>

              <button type="submit" className="btn btn-primary">
                Apply
              </button>
              <button
                type="button"
                className="btn"
                onClick={() => {
                  setDraftFilters(INITIAL_ENDPOINT_FILTERS);
                  setAppliedFilters(INITIAL_ENDPOINT_FILTERS);
                  setCursorHistory([null]);
                  setCurrentCursor(null);
                }}
              >
                Reset
              </button>
            </form>
          </Card>

          {error && (
            <ErrorBanner
              message={error}
              onRetry={() => void loadAdminEndpoints(currentCursor, appliedFilters)}
            />
          )}

          <Card
            title="Registered Webhook Endpoints"
            action={
              <span className="badge badge-neutral">
                <ShieldCheck size={12} />
                Signing Secrets Hidden
              </span>
            }
          >
            {loading ? (
              <div className="stack-form" aria-busy="true" aria-label="Loading webhook endpoints">
                {Array.from({ length: 4 }).map((_, idx) => (
                  <div key={idx} className="skeleton-card">
                    <div className="skeleton-line skeleton-medium" />
                    <div className="skeleton-line skeleton-short" />
                  </div>
                ))}
              </div>
            ) : adminEndpoints.length === 0 ? (
              <EmptyState
                title="No webhook endpoints found"
                badgeText="0 endpoints"
                description="No webhook endpoints match your current filters."
              />
            ) : (
              <>
                <DataTableShell
                  columns={[
                    'Endpoint ID',
                    'Merchant Name',
                    'Webhook URL',
                    'Status',
                    'Subscribed Events',
                    'Last Delivery',
                    'Created (UTC)',
                    'Actions',
                  ]}
                >
                  {adminEndpoints.map((ep) => (
                    <tr key={ep.publicId}>
                      <td className="mono">{ep.publicId}</td>
                      <td>
                        <Link to={`/admin/merchants/${ep.merchantPublicId}`}>{ep.merchantName}</Link>
                      </td>
                      <td className="mono" style={{ maxWidth: '240px', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                        {ep.url}
                      </td>
                      <td>
                        <StatusBadge label={ep.status} variant={getStatusBadgeVariant(ep.status)} />
                      </td>
                      <td>
                        <div style={{ display: 'flex', flexWrap: 'wrap', gap: '4px' }}>
                          {ep.subscribedEvents.map((evt) => (
                            <code key={evt} className="mono code-pill">
                              {evt}
                            </code>
                          ))}
                        </div>
                      </td>
                      <td>
                        {ep.lastDeliveryStatus ? (
                          <StatusBadge
                            label={ep.lastDeliveryStatus}
                            variant={getStatusBadgeVariant(ep.lastDeliveryStatus)}
                          />
                        ) : (
                          <span className="text-muted">None</span>
                        )}
                      </td>
                      <td>{formatUtcTimestamp(ep.createdAtUtc)}</td>
                      <td>
                        <div className="row-actions">
                          <button
                            type="button"
                            className="btn btn-sm"
                            onClick={() => navigate(`/admin/webhooks/${ep.publicId}`)}
                          >
                            <Eye size={13} />
                            <span>Details</span>
                          </button>
                          <button
                            type="button"
                            className="btn btn-sm"
                            onClick={() => {
                              setFormError(null);
                              setUrlInput(ep.url);
                              setSelectedEvents(ep.subscribedEvents);
                              setAdminEditTarget(ep);
                            }}
                          >
                            <Pencil size={13} />
                            <span>Edit</span>
                          </button>
                          {ep.status === 'Active' ? (
                            <button
                              type="button"
                              className="btn btn-sm btn-danger"
                              onClick={() => setAdminToggleTarget({ endpoint: ep, activate: false })}
                            >
                              <Power size={13} />
                              <span>Disable</span>
                            </button>
                          ) : (
                            <button
                              type="button"
                              className="btn btn-sm btn-primary"
                              onClick={() => setAdminToggleTarget({ endpoint: ep, activate: true })}
                            >
                              <Power size={13} />
                              <span>Enable</span>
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
                    Page {cursorHistory.length} · Showing {adminEndpoints.length} endpoint(s)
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
        </>
      )}

      {/* Merchant-only view */}
      {canReadMerchant && (
        <>
          {oneTimeSecret && (
            <div className="secret-reveal-box">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <strong>
                  One-Time Signing Secret for <code className="mono">{oneTimeSecret.endpointId}</code>
                </strong>
                <button type="button" className="btn btn-sm" onClick={() => setOneTimeSecret(null)}>
                  Dismiss
                </button>
              </div>
              <div className="secret-copy-row">
                <code className="mono code-pill" style={{ flex: 1 }}>
                  {oneTimeSecret.secret}
                </code>
                <button
                  type="button"
                  className="btn btn-sm btn-primary"
                  onClick={() => void navigator.clipboard.writeText(oneTimeSecret.secret)}
                >
                  <Copy size={13} />
                  Copy
                </button>
              </div>
            </div>
          )}

          {error && <ErrorBanner message={error} onRetry={() => void loadMerchantData(currentCursor)} />}

          <Card title="Registered Webhook Endpoints">
            {merchantEndpoints.length === 0 ? (
              <EmptyState
                title="No webhook endpoints configured"
                badgeText="0 endpoints"
                description="Register an HTTPS endpoint to receive signed asynchronous notifications."
              />
            ) : (
              <DataTableShell
                columns={['Endpoint ID', 'Destination URL', 'Status', 'Subscribed Events', 'Created (UTC)', 'Actions']}
              >
                {merchantEndpoints.map((ep) => (
                  <tr key={ep.publicId}>
                    <td className="mono">{ep.publicId}</td>
                    <td className="mono">{ep.url}</td>
                    <td>
                      <StatusBadge label={ep.status} variant={getStatusBadgeVariant(ep.status)} />
                    </td>
                    <td>
                      <div style={{ display: 'flex', flexWrap: 'wrap', gap: '4px' }}>
                        {ep.subscribedEvents.map((evt) => (
                          <code key={evt} className="mono code-pill">
                            {evt}
                          </code>
                        ))}
                      </div>
                    </td>
                    <td>{formatUtcTimestamp(ep.createdAtUtc)}</td>
                    <td>
                      {canWriteMerchant ? (
                        <div className="row-actions">
                          {ep.status === 'Active' ? (
                            <button
                              type="button"
                              className="btn btn-sm btn-danger"
                              onClick={() => setPendingMerchantAction({ kind: 'deactivate', endpoint: ep })}
                            >
                              Deactivate
                            </button>
                          ) : (
                            <button
                              type="button"
                              className="btn btn-sm btn-primary"
                              onClick={() => setPendingMerchantAction({ kind: 'activate', endpoint: ep })}
                            >
                              Activate
                            </button>
                          )}
                          <button
                            type="button"
                            className="btn btn-sm"
                            onClick={() => setPendingMerchantAction({ kind: 'rotate', endpoint: ep })}
                          >
                            <KeyRound size={13} />
                            Rotate Secret
                          </button>
                        </div>
                      ) : (
                        <span className="text-muted">Read-only</span>
                      )}
                    </td>
                  </tr>
                ))}
              </DataTableShell>
            )}
          </Card>

          <Card title="Webhook Delivery History">
            {merchantDeliveries.length === 0 ? (
              <EmptyState
                title="No webhook deliveries yet"
                badgeText="0 deliveries"
                description="Deliveries appear here once subscribed events fire."
              />
            ) : (
              <DataTableShell
                columns={['Delivery ID', 'Event Type', 'Status', 'Attempts', 'HTTP Status', 'Created (UTC)', 'Actions']}
              >
                {merchantDeliveries.map((d) => {
                  const eligible =
                    canWriteMerchant &&
                    ['Failed', 'DeadLettered', 'Retrying'].includes(d.status);
                  return (
                    <tr key={d.deliveryId}>
                      <td className="mono">{d.deliveryId}</td>
                      <td>
                        <code className="mono code-pill">{d.eventType}</code>
                      </td>
                      <td>
                        <StatusBadge label={d.status} variant={getStatusBadgeVariant(d.status)} />
                      </td>
                      <td className="mono">
                        {d.attemptCount}/{d.maxAttempts}
                      </td>
                      <td className="mono">{d.lastResponseStatusCode ?? '—'}</td>
                      <td>{formatUtcTimestamp(d.createdAtUtc)}</td>
                      <td>
                        {eligible ? (
                          <button
                            type="button"
                            className="btn btn-sm btn-primary"
                            disabled={submitting}
                            onClick={() => void handleMerchantRetryDelivery(d.deliveryId)}
                          >
                            <RotateCw size={13} />
                            Retry
                          </button>
                        ) : (
                          <span className="text-muted">—</span>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </DataTableShell>
            )}
          </Card>
        </>
      )}

      {/* Admin Edit Modal */}
      <Modal
        open={adminEditTarget !== null}
        title={adminEditTarget ? `Edit Endpoint · ${adminEditTarget.publicId}` : ''}
        onClose={() => !submitting && setAdminEditTarget(null)}
      >
        <form className="stack-form" onSubmit={handleAdminEditSubmit}>
          {formError && <ErrorBanner title="Validation error" message={formError} />}
          <label className="form-field">
            <span>Destination URL (SSRF-protected)</span>
            <input
              type="url"
              className="input-control mono"
              value={urlInput}
              onChange={(e) => setUrlInput(e.target.value)}
              required
            />
          </label>
          <div className="form-field">
            <span>Subscribed Events</span>
            <div className="scope-grid">
              {WEBHOOK_EVENT_TYPES.map((evt) => (
                <label key={evt} className="checkbox-pill">
                  <input
                    type="checkbox"
                    checked={selectedEvents.includes(evt)}
                    onChange={() => toggleEvent(evt)}
                  />
                  <span className="mono">{evt}</span>
                </label>
              ))}
            </div>
          </div>
          <div className="form-actions">
            <button type="button" className="btn" onClick={() => setAdminEditTarget(null)} disabled={submitting}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={submitting}>
              {submitting ? 'Saving...' : 'Save Changes'}
            </button>
          </div>
        </form>
      </Modal>

      {/* Merchant Create Modal */}
      <Modal
        open={createOpen}
        title="Add Webhook Endpoint"
        onClose={() => !submitting && setCreateOpen(false)}
      >
        <form className="stack-form" onSubmit={handleMerchantCreateEndpoint}>
          {formError && <ErrorBanner title="Validation error" message={formError} />}
          <label className="form-field">
            <span>Destination URL (HTTPS required in production)</span>
            <input
              type="url"
              className="input-control mono"
              placeholder="https://merchant.example/webhooks/payment-gateway"
              value={urlInput}
              onChange={(e) => setUrlInput(e.target.value)}
              required
            />
          </label>
          <div className="form-field">
            <span>Subscribed Events</span>
            <div className="scope-grid">
              {WEBHOOK_EVENT_TYPES.map((evt) => (
                <label key={evt} className="checkbox-pill">
                  <input
                    type="checkbox"
                    checked={selectedEvents.includes(evt)}
                    onChange={() => toggleEvent(evt)}
                  />
                  <span className="mono">{evt}</span>
                </label>
              ))}
            </div>
          </div>
          <div className="form-actions">
            <button type="button" className="btn" onClick={() => setCreateOpen(false)} disabled={submitting}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={submitting}>
              {submitting ? 'Creating...' : 'Create Endpoint'}
            </button>
          </div>
        </form>
      </Modal>

      {adminToggleTarget && (
        <ConfirmDialog
          open
          title={adminToggleTarget.activate ? 'Enable Webhook Endpoint' : 'Disable Webhook Endpoint'}
          message={`${adminToggleTarget.activate ? 'Enable' : 'Disable'} endpoint ${adminToggleTarget.endpoint.publicId} (${adminToggleTarget.endpoint.url})?`}
          confirmLabel={adminToggleTarget.activate ? 'Enable' : 'Disable'}
          confirmDanger={!adminToggleTarget.activate}
          loading={submitting}
          onConfirm={() => void handleAdminConfirmToggle()}
          onCancel={() => !submitting && setAdminToggleTarget(null)}
        />
      )}

      {pendingMerchantAction && (
        <ConfirmDialog
          open
          title={
            pendingMerchantAction.kind === 'activate'
              ? 'Activate Webhook Endpoint'
              : pendingMerchantAction.kind === 'deactivate'
                ? 'Deactivate Webhook Endpoint'
                : 'Rotate Signing Secret'
          }
          message={`Confirm ${pendingMerchantAction.kind} for webhook endpoint ${pendingMerchantAction.endpoint.publicId}?`}
          confirmLabel={pendingMerchantAction.kind === 'rotate' ? 'Rotate Secret' : pendingMerchantAction.kind}
          confirmDanger={pendingMerchantAction.kind === 'deactivate'}
          loading={submitting}
          onConfirm={() => void handleMerchantConfirmAction()}
          onCancel={() => !submitting && setPendingMerchantAction(null)}
        />
      )}
    </div>
  );
}

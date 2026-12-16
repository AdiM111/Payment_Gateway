import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ArrowLeft, Pencil, Power, RefreshCw, RotateCw, ShieldCheck } from 'lucide-react';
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
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { webhookService } from '../../services/webhookService';
import {
  WEBHOOK_EVENT_TYPES,
  type AdminWebhookDeliverySummaryDto,
  type AdminWebhookEndpointDetailsDto,
} from '../../types/gateway';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';

export function WebhookDetailsPage() {
  const { endpointId } = useParams<{ endpointId: string }>();
  const { notify } = useToast();

  const [detail, setDetail] = useState<AdminWebhookEndpointDetailsDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Edit modal
  const [editOpen, setEditOpen] = useState(false);
  const [editUrl, setEditUrl] = useState('');
  const [editEvents, setEditEvents] = useState<string[]>([]);
  const [editError, setEditError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  // Toggle or retry confirmation
  const [toggleAction, setToggleAction] = useState<'activate' | 'deactivate' | null>(null);
  const [retryTarget, setRetryTarget] = useState<AdminWebhookDeliverySummaryDto | null>(null);
  const [processingAction, setProcessingAction] = useState(false);

  const loadDetails = useCallback(
    async (signal?: AbortSignal) => {
      if (!endpointId) return;
      setLoading(true);
      setError(null);
      try {
        const res = await webhookService.getAdminEndpointDetails(endpointId, signal);
        setDetail(res);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load endpoint details.');
        }
      } finally {
        setLoading(false);
      }
    },
    [endpointId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDetails(controller.signal);
    return () => controller.abort();
  }, [loadDetails]);

  const openEdit = () => {
    if (!detail) return;
    setEditUrl(detail.url);
    setEditEvents(detail.subscribedEvents);
    setEditError(null);
    setEditOpen(true);
  };

  const handleSaveEdit = async (e: FormEvent) => {
    e.preventDefault();
    if (!detail) return;
    setEditError(null);

    if (!editUrl.trim().startsWith('https://') && !editUrl.trim().startsWith('http://')) {
      setEditError('Webhook URL must be a valid HTTP/HTTPS URL.');
      return;
    }

    if (editEvents.length === 0) {
      setEditError('Select at least one subscribed event type.');
      return;
    }

    setSaving(true);
    try {
      await webhookService.updateAdminEndpoint(detail.publicId, {
        url: editUrl.trim(),
        subscribedEvents: editEvents,
      });
      notify('success', 'Endpoint updated', `${detail.publicId} configuration saved.`);
      setEditOpen(false);
      await loadDetails();
    } catch (err) {
      setEditError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Failed to update endpoint.',
      );
    } finally {
      setSaving(false);
    }
  };

  const handleConfirmToggle = async () => {
    if (!detail || !toggleAction) return;
    setProcessingAction(true);
    try {
      if (toggleAction === 'activate') {
        await webhookService.activateAdminEndpoint(detail.publicId);
        notify('success', 'Endpoint activated', `${detail.publicId} is active.`);
      } else {
        await webhookService.deactivateAdminEndpoint(detail.publicId);
        notify('warning', 'Endpoint deactivated', `${detail.publicId} is disabled.`);
      }
      setToggleAction(null);
      await loadDetails();
    } catch (err) {
      notify('error', 'Action failed', err instanceof Error ? err.message : 'Operation failed.');
    } finally {
      setProcessingAction(false);
    }
  };

  const handleConfirmRetry = async () => {
    if (!retryTarget) return;
    setProcessingAction(true);
    try {
      const result = await webhookService.retryAdminDelivery(retryTarget.deliveryId);
      notify(
        result.status === 'Succeeded' ? 'success' : 'warning',
        `Retry outcome: ${result.status}`,
        `HTTP ${result.lastResponseStatusCode ?? 'ERR'} · Attempts: ${result.attemptCount}/${result.maxAttempts}`,
      );
      setRetryTarget(null);
      await loadDetails();
    } catch (err) {
      notify(
        'error',
        'Retry failed',
        err instanceof Error ? err.message : 'Delivery retry could not be executed.',
      );
    } finally {
      setProcessingAction(false);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title={detail ? `Webhook Endpoint · ${detail.publicId}` : 'Webhook Endpoint Details'}
        subtitle="Inspect configured webhook destination, subscribed events, and recent deliveries."
        actions={
          <div className="row-actions">
            <Link to="/admin/webhooks" className="btn">
              <ArrowLeft size={14} />
              <span>Back to Endpoints</span>
            </Link>
            <button type="button" className="btn" onClick={() => void loadDetails()} disabled={loading}>
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
            {detail && (
              <>
                <button type="button" className="btn" onClick={openEdit}>
                  <Pencil size={14} />
                  <span>Edit Endpoint</span>
                </button>
                {detail.status === 'Active' ? (
                  <button
                    type="button"
                    className="btn btn-danger"
                    onClick={() => setToggleAction('deactivate')}
                  >
                    <Power size={14} />
                    <span>Deactivate</span>
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary"
                    onClick={() => setToggleAction('activate')}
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

      {error && <ErrorBanner message={error} onRetry={() => void loadDetails()} />}

      {loading ? (
        <Card>
          <LoadingSpinner label="Loading endpoint details..." />
        </Card>
      ) : (
        detail && (
          <>
            <Card
              title="Endpoint & Merchant Overview"
              action={
                <span className="badge badge-neutral">
                  <ShieldCheck size={12} />
                  Signing Secrets Redacted
                </span>
              }
            >
              <dl className="detail-grid">
                <div>
                  <dt className="text-muted">Endpoint ID</dt>
                  <dd className="mono">{detail.publicId}</dd>
                </div>
                <div>
                  <dt className="text-muted">Merchant</dt>
                  <dd>
                    <Link to={`/admin/merchants/${detail.merchantPublicId}`}>
                      {detail.merchantName} ({detail.merchantPublicId})
                    </Link>
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Endpoint Status</dt>
                  <dd>
                    <StatusBadge
                      label={detail.status}
                      variant={getStatusBadgeVariant(detail.status)}
                    />
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Configured URL</dt>
                  <dd className="mono" style={{ wordBreak: 'break-all' }}>
                    {detail.url}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted">Consecutive Failures</dt>
                  <dd className="mono">{detail.consecutiveFailures}</dd>
                </div>
                <div>
                  <dt className="text-muted">Created (UTC)</dt>
                  <dd>{formatUtcTimestamp(detail.createdAtUtc)}</dd>
                </div>
                <div>
                  <dt className="text-muted">Updated (UTC)</dt>
                  <dd>{formatUtcTimestamp(detail.updatedAtUtc)}</dd>
                </div>
                <div>
                  <dt className="text-muted">Paused At (UTC)</dt>
                  <dd>{formatUtcTimestamp(detail.pausedAtUtc)}</dd>
                </div>
              </dl>

              <div style={{ marginTop: '14px' }}>
                <span className="text-muted" style={{ display: 'block', marginBottom: '6px' }}>
                  Subscribed Events
                </span>
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: '6px' }}>
                  {detail.subscribedEvents.map((evt) => (
                    <code key={evt} className="mono code-pill">
                      {evt}
                    </code>
                  ))}
                </div>
              </div>
            </Card>

            <Card
              title={`Recent Delivery History (${detail.recentDeliveries.length})`}
              action={
                <Link
                  to={`/admin/webhooks/deliveries?endpointId=${encodeURIComponent(detail.publicId)}`}
                  className="btn btn-sm"
                >
                  Filter All Deliveries
                </Link>
              }
            >
              {detail.recentDeliveries.length === 0 ? (
                <EmptyState
                  title="No deliveries dispatched yet"
                  badgeText="0 deliveries"
                  description="Deliveries to this endpoint will appear here."
                />
              ) : (
                <DataTableShell
                  columns={[
                    'Delivery ID',
                    'Event Type',
                    'Status',
                    'HTTP Code',
                    'Attempts',
                    'Sanitized Error',
                    'Last Attempt (UTC)',
                    'Actions',
                  ]}
                >
                  {detail.recentDeliveries.map((d) => (
                    <tr key={d.deliveryId}>
                      <td className="mono">{d.deliveryId}</td>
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
                      <td>{d.sanitizedError ?? '—'}</td>
                      <td>{formatUtcTimestamp(d.lastAttemptAtUtc ?? d.createdAtUtc)}</td>
                      <td>
                        {d.canRetry ? (
                          <button
                            type="button"
                            className="btn btn-sm btn-primary"
                            disabled={processingAction}
                            onClick={() => setRetryTarget(d)}
                          >
                            <RotateCw size={13} />
                            <span>Retry</span>
                          </button>
                        ) : (
                          <span className="text-muted">—</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </DataTableShell>
              )}
            </Card>
          </>
        )
      )}

      <Modal
        open={editOpen}
        title="Edit Webhook Endpoint"
        onClose={() => !saving && setEditOpen(false)}
      >
        <form className="stack-form" onSubmit={handleSaveEdit}>
          {editError && <ErrorBanner title="Validation error" message={editError} />}
          <label className="form-field">
            <span>Destination URL (SSRF-protected HTTPS in production)</span>
            <input
              type="url"
              className="input-control mono"
              value={editUrl}
              onChange={(e) => setEditUrl(e.target.value)}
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
                    checked={editEvents.includes(evt)}
                    onChange={() =>
                      setEditEvents((prev) =>
                        prev.includes(evt) ? prev.filter((x) => x !== evt) : [...prev, evt],
                      )
                    }
                  />
                  <span className="mono">{evt}</span>
                </label>
              ))}
            </div>
          </div>
          <div className="form-actions">
            <button type="button" className="btn" onClick={() => setEditOpen(false)} disabled={saving}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={saving}>
              {saving ? 'Saving...' : 'Save Endpoint'}
            </button>
          </div>
        </form>
      </Modal>

      {detail && toggleAction && (
        <ConfirmDialog
          open
          title={toggleAction === 'activate' ? 'Activate Endpoint' : 'Deactivate Endpoint'}
          message={`${toggleAction === 'activate' ? 'Enable' : 'Disable'} webhook endpoint ${detail.publicId}?`}
          confirmLabel={toggleAction === 'activate' ? 'Activate' : 'Deactivate'}
          confirmDanger={toggleAction === 'deactivate'}
          loading={processingAction}
          onConfirm={() => void handleConfirmToggle()}
          onCancel={() => !processingAction && setToggleAction(null)}
        />
      )}

      {retryTarget && (
        <ConfirmDialog
          open
          title="Retry Webhook Delivery"
          message={`Dispatch a signed manual retry for delivery ${retryTarget.deliveryId} (${retryTarget.eventType}) to ${retryTarget.endpointUrl}?`}
          confirmLabel="Confirm Retry"
          loading={processingAction}
          onConfirm={() => void handleConfirmRetry()}
          onCancel={() => !processingAction && setRetryTarget(null)}
        />
      )}
    </div>
  );
}

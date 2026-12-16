import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ArrowLeft, Copy, RefreshCw, RotateCw, ShieldAlert, ShieldCheck } from 'lucide-react';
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
import { useToast } from '../../contexts/ToastContext';
import { apiCredentialService } from '../../services/apiCredentialService';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import type { AdminApiCredentialDetailsDto, CreatedApiCredentialDto } from '../../types/gateway';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';

export function ApiCredentialDetailsPage() {
  const { credentialId } = useParams<{ credentialId: string }>();
  const { notify } = useToast();

  const [detail, setDetail] = useState<AdminApiCredentialDetailsDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [actionType, setActionType] = useState<'revoke' | 'rotate' | null>(null);
  const [submitting, setSubmitting] = useState(false);

  // In-memory only: cleared automatically on unmount or dismiss
  const [oneTimeSecret, setOneTimeSecret] = useState<CreatedApiCredentialDto | null>(null);

  useEffect(() => {
    return () => {
      setOneTimeSecret(null);
    };
  }, []);

  const loadDetails = useCallback(
    async (signal?: AbortSignal) => {
      if (!credentialId) return;
      setLoading(true);
      setError(null);
      try {
        const data = await apiCredentialService.getAdminCredentialDetails(credentialId, signal);
        setDetail(data);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load credential details.');
        }
      } finally {
        setLoading(false);
      }
    },
    [credentialId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadDetails(controller.signal);
    return () => controller.abort();
  }, [loadDetails]);

  const handleConfirmAction = async () => {
    if (!detail || !actionType) return;
    setSubmitting(true);
    try {
      if (actionType === 'revoke') {
        await apiCredentialService.revokeCredential(detail.publicId);
        notify('warning', 'Credential revoked', `${detail.keyPrefix} can no longer authenticate.`);
      } else {
        const rotated = await apiCredentialService.rotateCredential(detail.publicId);
        setOneTimeSecret(rotated);
        notify(
          'success',
          'Credential rotated',
          `Old key ${detail.keyPrefix} invalidated; new credential ${rotated.credential.publicId} issued.`,
        );
      }
      setActionType(null);
      await loadDetails();
    } catch (err) {
      notify('error', 'Action failed', err instanceof Error ? err.message : 'Credential operation failed.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <PageHeader
        title={detail ? `Credential: ${detail.name}` : 'API Credential Details'}
        subtitle="Non-secret metadata, environment classification, lifecycle timestamps, and immutable security audit events."
        actions={
          <div style={{ display: 'flex', gap: '10px', flexWrap: 'wrap' }}>
            <Link to="/admin/api-credentials" className="btn">
              <ArrowLeft size={14} />
              <span>Back to Credentials</span>
            </Link>
            <button type="button" className="btn" onClick={() => void loadDetails()} disabled={loading}>
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
            {detail && !detail.revokedAtUtc && (
              <>
                <button
                  type="button"
                  className="btn"
                  onClick={() => setActionType('rotate')}
                  disabled={submitting}
                >
                  <RotateCw size={14} />
                  <span>Rotate</span>
                </button>
                <button
                  type="button"
                  className="btn btn-danger"
                  onClick={() => setActionType('revoke')}
                  disabled={submitting}
                >
                  Revoke
                </button>
              </>
            )}
          </div>
        }
      />

      {error && <ErrorBanner message={error} onRetry={() => void loadDetails()} />}

      {oneTimeSecret && (
        <div className="secret-reveal-box" role="alert">
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '12px' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '8px' }}>
              <ShieldAlert size={18} />
              <strong>New Rotated API Key Secret — Copy Now</strong>
            </div>
            <button
              type="button"
              className="btn btn-sm"
              onClick={() => setOneTimeSecret(null)}
            >
              Dismiss
            </button>
          </div>
          <p style={{ margin: '6px 0 10px', fontSize: '0.86rem' }}>
            New credential <span className="mono">{oneTimeSecret.credential.publicId}</span> is now active. This secret is shown once and never stored in the browser.
          </p>
          <div className="secret-copy-row">
            <code className="mono" style={{ wordBreak: 'break-all' }}>
              {oneTimeSecret.plaintextApiKey}
            </code>
            <button
              type="button"
              className="btn btn-sm"
              onClick={() => {
                void navigator.clipboard?.writeText(oneTimeSecret.plaintextApiKey);
                notify('info', 'Copied', 'Plaintext API key copied to clipboard.');
              }}
            >
              <Copy size={14} />
              <span>Copy</span>
            </button>
          </div>
        </div>
      )}

      {loading ? (
        <Card>
          <LoadingSpinner label="Loading credential details..." />
        </Card>
      ) : detail ? (
        <div className="stack-grid" style={{ display: 'grid', gap: '16px' }}>
          <Card title="Credential Profile">
            <div
              style={{
                display: 'grid',
                gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))',
                gap: '16px',
              }}
            >
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Credential ID</div>
                <div className="mono" style={{ fontWeight: 600 }}>{detail.publicId}</div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Merchant</div>
                <div style={{ fontWeight: 600 }}>
                  <Link to={`/admin/merchants/${detail.merchantPublicId}`} style={{ color: 'var(--brand-primary)' }}>
                    {detail.merchantName}
                  </Link>
                </div>
                <div className="mono" style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>
                  {detail.merchantPublicId} ({detail.merchantStatus})
                </div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Masked API Key</div>
                <code className="mono code-pill">{detail.maskedKey}</code>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Environment</div>
                <div>
                  <StatusBadge
                    label={detail.environment}
                    variant={detail.environment.toLowerCase() === 'live' ? 'warning' : 'neutral'}
                  />
                </div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Status</div>
                <div>
                  <StatusBadge label={detail.status} variant={getStatusBadgeVariant(detail.status)} />
                </div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Created (UTC)</div>
                <div>{formatUtcTimestamp(detail.createdAtUtc)}</div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Last Used (UTC)</div>
                <div>{formatUtcTimestamp(detail.lastUsedAtUtc)}</div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Expires (UTC)</div>
                <div>{formatUtcTimestamp(detail.expiresAtUtc)}</div>
              </div>
              <div>
                <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>Revoked (UTC)</div>
                <div>{formatUtcTimestamp(detail.revokedAtUtc)}</div>
              </div>
            </div>

            <div style={{ marginTop: '16px' }}>
              <div style={{ fontSize: '0.78rem', color: 'var(--text-muted)', marginBottom: '6px' }}>
                Authorized Scopes
              </div>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: '6px' }}>
                {detail.scopes.map((scope) => (
                  <span key={scope} className="mono code-pill">
                    {scope}
                  </span>
                ))}
              </div>
            </div>
          </Card>

          <Card title="Security Audit History">
            {detail.auditEvents.length === 0 ? (
              <EmptyState
                icon={<ShieldCheck size={20} />}
                title="No audit events recorded"
                description="Lifecycle events (generation, rotation, revocation, and authentication failures) appear here."
                badgeText="Audit"
              />
            ) : (
              <DataTableShell columns={['Timestamp (UTC)', 'Action', 'Outcome', 'Actor', 'Details']}>
                {detail.auditEvents.map((ev, idx) => (
                  <tr key={`${ev.action}-${ev.occurredAtUtc}-${idx}`}>
                    <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(ev.occurredAtUtc)}</td>
                    <td className="mono" style={{ fontSize: '0.8rem' }}>{ev.action}</td>
                    <td>
                      <StatusBadge
                        label={ev.outcome}
                        variant={ev.outcome === 'success' ? 'success' : 'danger'}
                      />
                    </td>
                    <td className="mono" style={{ fontSize: '0.8rem' }}>{ev.actor}</td>
                    <td className="mono" style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>
                      {ev.details ?? '—'}
                    </td>
                  </tr>
                ))}
              </DataTableShell>
            )}
          </Card>
        </div>
      ) : null}

      <ConfirmDialog
        open={actionType !== null}
        title={actionType === 'revoke' ? 'Revoke API Credential' : 'Rotate API Credential'}
        message={
          actionType === 'revoke'
            ? `Revoking ${detail?.maskedKey} will immediately stop authentication and can break integrations using this key.`
            : `Rotating ${detail?.maskedKey} immediately revokes the current key (zero grace period) and issues a new one-time secret.`
        }
        confirmLabel={actionType === 'revoke' ? 'Revoke Key' : 'Rotate Key'}
        confirmDanger={actionType === 'revoke'}
        loading={submitting}
        onConfirm={() => void handleConfirmAction()}
        onCancel={() => setActionType(null)}
      />
    </>
  );
}

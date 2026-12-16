import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import {
  Copy,
  Eye,
  KeyRound,
  Plus,
  RefreshCw,
  RotateCw,
  ShieldAlert,
} from 'lucide-react';
import {
  Card,
  ConfirmDialog,
  DataTableShell,
  EmptyState,
  ErrorBanner,
  LoadingSpinner,
  MissingApiNotice,
  Modal,
  PageHeader,
  StatusBadge,
} from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { apiCredentialService } from '../../services/apiCredentialService';
import { isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import {
  GATEWAY_SCOPES,
  type AdminApiCredentialSummaryDto,
  type CreatedApiCredentialDto,
  type CredentialEnvironment,
  type MerchantDto,
} from '../../types/gateway';
import { formatUtcTimestamp, getStatusBadgeVariant } from '../../utils/formatters';

function getEnvironmentVariant(env: string): 'warning' | 'neutral' {
  return env.toLowerCase() === 'live' ? 'warning' : 'neutral';
}

export function ApiCredentialsPage() {
  const { isAdmin, isMerchant, merchantProfile } = useAuth();
  const { notify } = useToast();

  const [merchants, setMerchants] = useState<MerchantDto[]>([]);
  const [credentials, setCredentials] = useState<AdminApiCredentialSummaryDto[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);

  // Filters & pagination
  const [searchInput, setSearchInput] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [merchantFilter, setMerchantFilter] = useState('');
  const [environmentFilter, setEnvironmentFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const [pageIndex, setPageIndex] = useState(0);

  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Create modal
  const [createOpen, setCreateOpen] = useState(false);
  const [createMerchantId, setCreateMerchantId] = useState('');
  const [createEnvironment, setCreateEnvironment] = useState<CredentialEnvironment>('Test');
  const [keyName, setKeyName] = useState('');
  const [selectedScopes, setSelectedScopes] = useState<string[]>(['payments:read', 'payments:write']);
  const [expiryDays, setExpiryDays] = useState('90');
  const [submitting, setSubmitting] = useState(false);

  // In-memory only: cleared automatically on unmount, logout, or dialog dismissal
  const [oneTimeSecret, setOneTimeSecret] = useState<CreatedApiCredentialDto | null>(null);

  // Revoke / Rotate confirmation
  const [actionTarget, setActionTarget] = useState<{
    cred: AdminApiCredentialSummaryDto;
    action: 'revoke' | 'rotate';
  } | null>(null);

  useEffect(() => {
    return () => {
      setOneTimeSecret(null);
    };
  }, []);

  useEffect(() => {
    if (!isAdmin) return;
    const controller = new AbortController();

    merchantService
      .listMerchants(100, undefined, controller.signal)
      .then((res) => {
        setMerchants(res.items);
        if (res.items.length > 0 && !createMerchantId) {
          setCreateMerchantId(res.items[0].publicId);
        }
      })
      .catch((err) => {
        if (!isRequestCanceled(err)) {
          // Merchant dropdown is an auxiliary filter; credential loading handles primary error state
        }
      });

    return () => controller.abort();
  }, [isAdmin, createMerchantId]);

  const loadCredentials = useCallback(
    async (signal?: AbortSignal) => {
      setLoading(true);
      setError(null);
      try {
        if (isAdmin) {
          const result = await apiCredentialService.listAdminCredentials(
            {
              pageSize: 20,
              cursor,
              search: searchQuery || undefined,
              merchantId: merchantFilter || undefined,
              environment: environmentFilter || undefined,
              status: statusFilter || undefined,
              sortDirection: 'desc',
            },
            signal,
          );
          setCredentials(result.items);
          setNextCursor(result.nextCursor);
          setHasMore(result.hasMore);
        } else if (isMerchant && merchantProfile) {
          const own = await apiCredentialService.listOwnMerchantCredentials(signal);
          const mapped: AdminApiCredentialSummaryDto[] = own.map((c) => {
            const env: CredentialEnvironment = c.keyPrefix.startsWith('pg_live_') ? 'Live' : 'Test';
            const status = c.revokedAtUtc ? 'Revoked' : c.isActive ? 'Active' : 'Expired';
            return {
              publicId: c.publicId,
              merchantPublicId: c.merchantPublicId,
              merchantName: merchantProfile.name,
              name: c.name,
              keyPrefix: c.keyPrefix,
              maskedKey: `${c.keyPrefix}.••••••••`,
              environment: env,
              scopes: c.scopes,
              status,
              isActive: c.isActive,
              createdAtUtc: c.createdAtUtc,
              expiresAtUtc: c.expiresAtUtc,
              revokedAtUtc: c.revokedAtUtc,
              lastUsedAtUtc: c.lastUsedAtUtc,
            };
          });
          setCredentials(mapped);
          setNextCursor(null);
          setHasMore(false);
        } else {
          setCredentials([]);
          setNextCursor(null);
          setHasMore(false);
        }
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load API credentials.');
        }
      } finally {
        setLoading(false);
      }
    },
    [
      isAdmin,
      isMerchant,
      merchantProfile,
      cursor,
      searchQuery,
      merchantFilter,
      environmentFilter,
      statusFilter,
    ],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadCredentials(controller.signal);
    return () => controller.abort();
  }, [loadCredentials]);

  const handleSearchSubmit = (e: FormEvent) => {
    e.preventDefault();
    setCursor(undefined);
    setPageIndex(0);
    setSearchQuery(searchInput.trim());
  };

  const resetFilters = () => {
    setSearchInput('');
    setSearchQuery('');
    setMerchantFilter('');
    setEnvironmentFilter('');
    setStatusFilter('');
    setCursor(undefined);
    setPageIndex(0);
  };

  const toggleScope = (scope: string) => {
    setSelectedScopes((prev) =>
      prev.includes(scope) ? prev.filter((s) => s !== scope) : [...prev, scope],
    );
  };

  const openCreateModal = () => {
    setOneTimeSecret(null);
    if (merchantFilter) {
      setCreateMerchantId(merchantFilter);
    } else if (!createMerchantId && merchants.length > 0) {
      setCreateMerchantId(merchants[0].publicId);
    }
    setCreateOpen(true);
  };

  const handleGenerate = async (e: FormEvent) => {
    e.preventDefault();
    if (!createMerchantId) {
      notify('warning', 'Validation', 'Select a merchant for this API credential.');
      return;
    }
    if (!keyName.trim()) {
      notify('warning', 'Validation', 'Credential name is required.');
      return;
    }
    if (selectedScopes.length === 0) {
      notify('warning', 'Validation', 'Select at least one authorization scope.');
      return;
    }

    setSubmitting(true);
    try {
      const days = Number(expiryDays);
      const expiresAtUtc =
        Number.isFinite(days) && days > 0
          ? new Date(Date.now() + days * 24 * 60 * 60 * 1000).toISOString()
          : null;

      const created = await apiCredentialService.generateCredential(createMerchantId, {
        name: keyName.trim(),
        scopes: selectedScopes,
        expiresAtUtc,
        environment: createEnvironment,
      });

      setCreateOpen(false);
      setKeyName('');
      setOneTimeSecret(created);
      notify('success', 'API credential generated', 'Copy the plaintext key now — it is shown once.');
      setCursor(undefined);
      setPageIndex(0);
      await loadCredentials();
    } catch (err) {
      notify('error', 'Generation failed', err instanceof Error ? err.message : 'Unable to create credential.');
    } finally {
      setSubmitting(false);
    }
  };

  const handleConfirmAction = async () => {
    if (!actionTarget) return;
    setSubmitting(true);
    try {
      if (actionTarget.action === 'revoke') {
        await apiCredentialService.revokeCredential(actionTarget.cred.publicId);
        notify('warning', 'Credential revoked', `${actionTarget.cred.keyPrefix} can no longer authenticate.`);
      } else {
        const rotated = await apiCredentialService.rotateCredential(actionTarget.cred.publicId);
        setOneTimeSecret(rotated);
        notify('success', 'Credential rotated', 'Old key immediately invalidated and new key generated.');
      }
      setActionTarget(null);
      await loadCredentials();
    } catch (err) {
      notify('error', 'Action failed', err instanceof Error ? err.message : 'Credential operation failed.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <PageHeader
        title="API Credentials"
        subtitle="Cross-merchant API key inventory, Test/Live mode governance, rotation, and immediate revocation. Stored secrets are hashed one-way and never re-displayed."
        actions={
          <div style={{ display: 'flex', gap: '10px' }}>
            <button type="button" className="btn" onClick={() => void loadCredentials()} disabled={loading}>
              <RefreshCw size={14} />
              <span>Refresh</span>
            </button>
            {isAdmin && (
              <button
                type="button"
                className="btn btn-primary"
                onClick={openCreateModal}
                disabled={merchants.length === 0}
              >
                <Plus size={15} />
                <span>Generate API Key</span>
              </button>
            )}
          </div>
        }
      />

      {!isAdmin && (
        <MissingApiNotice
          title="Admin authentication required for cross-merchant credential management"
          description={
            isMerchant
              ? `Viewing read-only credential metadata for ${merchantProfile?.name} via GET /api/v1/merchant/credentials. Sign in with an Admin Key to generate, rotate, or revoke credentials.`
              : 'Sign in with an Admin Key to manage merchant credentials.'
          }
          missingEndpoints={[
            'GET /api/v1/admin/api-credentials',
            'POST /api/v1/admin/merchants/{id}/credentials',
            'POST /api/v1/admin/api-credentials/{id}/rotate',
            'POST /api/v1/admin/api-credentials/{id}/revoke',
          ]}
        />
      )}

      {error && <ErrorBanner message={error} onRetry={() => void loadCredentials()} />}

      {oneTimeSecret && (
        <div className="secret-reveal-box" role="alert">
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '12px' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '8px' }}>
              <ShieldAlert size={18} />
              <strong>One-Time API Key Secret — Copy Now</strong>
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
            This complete secret is returned once by the backend and cannot be viewed again once dismissed or when you leave this page. It is never saved to browser storage.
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

      <Card>
        {isAdmin && (
          <div className="toolbar" style={{ flexWrap: 'wrap', gap: '12px', alignItems: 'flex-end' }}>
            <form onSubmit={handleSearchSubmit} style={{ display: 'flex', gap: '8px', flex: '1 1 260px' }}>
              <div className="form-field" style={{ flex: 1 }}>
                <label htmlFor="cred-search">Search Credential / Merchant</label>
                <input
                  id="cred-search"
                  type="search"
                  className="input-control"
                  value={searchInput}
                  onChange={(e) => setSearchInput(e.target.value)}
                  placeholder="key_..., mrc_..., key prefix, or name"
                />
              </div>
              <button type="submit" className="btn" style={{ alignSelf: 'flex-end' }}>
                Search
              </button>
            </form>

            <div className="form-field" style={{ minWidth: '200px' }}>
              <label htmlFor="cred-merchant-select">Merchant</label>
              <select
                id="cred-merchant-select"
                className="input-control"
                value={merchantFilter}
                onChange={(e) => {
                  setCursor(undefined);
                  setPageIndex(0);
                  setMerchantFilter(e.target.value);
                }}
              >
                <option value="">All Merchants</option>
                {merchants.map((m) => (
                  <option key={m.publicId} value={m.publicId}>
                    {m.name} ({m.publicId})
                  </option>
                ))}
              </select>
            </div>

            <div className="form-field" style={{ minWidth: '140px' }}>
              <label htmlFor="cred-env-filter">Environment</label>
              <select
                id="cred-env-filter"
                className="input-control"
                value={environmentFilter}
                onChange={(e) => {
                  setCursor(undefined);
                  setPageIndex(0);
                  setEnvironmentFilter(e.target.value);
                }}
              >
                <option value="">All Modes</option>
                <option value="Test">Test</option>
                <option value="Live">Live</option>
              </select>
            </div>

            <div className="form-field" style={{ minWidth: '140px' }}>
              <label htmlFor="cred-status-filter">Status</label>
              <select
                id="cred-status-filter"
                className="input-control"
                value={statusFilter}
                onChange={(e) => {
                  setCursor(undefined);
                  setPageIndex(0);
                  setStatusFilter(e.target.value);
                }}
              >
                <option value="">All Statuses</option>
                <option value="Active">Active</option>
                <option value="Revoked">Revoked</option>
                <option value="Expired">Expired</option>
              </select>
            </div>

            {(searchQuery || merchantFilter || environmentFilter || statusFilter) && (
              <button type="button" className="btn btn-sm" onClick={resetFilters}>
                Clear Filters
              </button>
            )}
          </div>
        )}

        {loading ? (
          <LoadingSpinner label="Loading credentials..." />
        ) : credentials.length === 0 ? (
          <EmptyState
            icon={<KeyRound size={20} />}
            title="No API credentials found"
            description="Adjust filters or generate a new API credential for a merchant."
            badgeText="Credentials"
          />
        ) : (
          <>
            <DataTableShell
              columns={[
                'Credential ID & Name',
                'Merchant',
                'Masked Key',
                'Environment',
                'Scopes',
                'Status',
                'Created (UTC)',
                'Last Used (UTC)',
                'Actions',
              ]}
            >
              {credentials.map((cred) => (
                <tr key={cred.publicId}>
                  <td>
                    <div style={{ fontWeight: 600 }}>
                      {isAdmin ? (
                        <Link to={`/admin/api-credentials/${cred.publicId}`} style={{ color: 'var(--brand-primary)' }}>
                          {cred.name}
                        </Link>
                      ) : (
                        cred.name
                      )}
                    </div>
                    <div className="mono" style={{ fontSize: '0.78rem', color: 'var(--text-muted)' }}>
                      {cred.publicId}
                    </div>
                  </td>
                  <td>
                    <div style={{ fontWeight: 500 }}>
                      {isAdmin ? (
                        <Link to={`/admin/merchants/${cred.merchantPublicId}`} style={{ color: 'inherit' }}>
                          {cred.merchantName}
                        </Link>
                      ) : (
                        cred.merchantName
                      )}
                    </div>
                    <div className="mono" style={{ fontSize: '0.76rem', color: 'var(--text-muted)' }}>
                      {cred.merchantPublicId}
                    </div>
                  </td>
                  <td>
                    <code className="mono code-pill">{cred.maskedKey}</code>
                  </td>
                  <td>
                    <StatusBadge
                      label={cred.environment}
                      variant={getEnvironmentVariant(cred.environment)}
                    />
                  </td>
                  <td>
                    <div style={{ display: 'flex', flexWrap: 'wrap', gap: '4px' }}>
                      {cred.scopes.map((scope) => (
                        <span key={scope} className="mono code-pill">
                          {scope}
                        </span>
                      ))}
                    </div>
                  </td>
                  <td>
                    <StatusBadge
                      label={cred.status}
                      variant={getStatusBadgeVariant(cred.status)}
                    />
                  </td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(cred.createdAtUtc)}</td>
                  <td style={{ fontSize: '0.8rem' }}>{formatUtcTimestamp(cred.lastUsedAtUtc)}</td>
                  <td>
                    {isAdmin ? (
                      <div className="row-actions">
                        <Link
                          to={`/admin/api-credentials/${cred.publicId}`}
                          className="btn btn-sm"
                          title="Inspect credential details & audit trail"
                        >
                          <Eye size={13} />
                          <span>Details</span>
                        </Link>
                        {!cred.revokedAtUtc && (
                          <>
                            <button
                              type="button"
                              className="btn btn-sm"
                              onClick={() => setActionTarget({ cred, action: 'rotate' })}
                            >
                              <RotateCw size={13} />
                              <span>Rotate</span>
                            </button>
                            <button
                              type="button"
                              className="btn btn-sm btn-danger"
                              onClick={() => setActionTarget({ cred, action: 'revoke' })}
                            >
                              Revoke
                            </button>
                          </>
                        )}
                      </div>
                    ) : (
                      <span style={{ fontSize: '0.8rem', color: 'var(--text-muted)' }}>Read-only</span>
                    )}
                  </td>
                </tr>
              ))}
            </DataTableShell>

            {isAdmin && (pageIndex > 0 || hasMore) && (
              <div className="pagination-bar" style={{ marginTop: '14px', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <span style={{ fontSize: '0.84rem', color: 'var(--text-muted)' }}>
                  Page {pageIndex + 1} · Showing {credentials.length} credential(s)
                </span>
                <div style={{ display: 'flex', gap: '8px' }}>
                  {pageIndex > 0 && (
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => {
                        setCursor(undefined);
                        setPageIndex(0);
                      }}
                    >
                      First Page
                    </button>
                  )}
                  {hasMore && nextCursor && (
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => {
                        setCursor(nextCursor);
                        setPageIndex((p) => p + 1);
                      }}
                    >
                      Next Page
                    </button>
                  )}
                </div>
              </div>
            )}
          </>
        )}
      </Card>

      <Modal open={createOpen} title="Generate Merchant API Key" onClose={() => setCreateOpen(false)}>
        <form onSubmit={handleGenerate} className="stack-form">
          <div className="form-field">
            <label htmlFor="cred-generate-merchant">Merchant</label>
            <select
              id="cred-generate-merchant"
              className="input-control"
              required
              value={createMerchantId}
              onChange={(e) => setCreateMerchantId(e.target.value)}
            >
              {merchants.map((m) => (
                <option key={m.publicId} value={m.publicId}>
                  {m.name} ({m.publicId})
                </option>
              ))}
            </select>
          </div>
          <div className="form-field">
            <label htmlFor="cred-environment">Environment</label>
            <select
              id="cred-environment"
              className="input-control"
              value={createEnvironment}
              onChange={(e) => setCreateEnvironment(e.target.value as CredentialEnvironment)}
            >
              <option value="Test">Test (pg_test_...)</option>
              <option value="Live">Live (pg_live_...)</option>
            </select>
          </div>
          <div className="form-field">
            <label htmlFor="cred-name">Credential Name</label>
            <input
              id="cred-name"
              required
              value={keyName}
              onChange={(e) => setKeyName(e.target.value)}
              placeholder="Backend Production Key"
            />
          </div>
          <div className="form-field">
            <label>Authorized Scopes</label>
            <div className="scope-grid">
              {GATEWAY_SCOPES.map((scope) => (
                <label key={scope} className="checkbox-pill">
                  <input
                    type="checkbox"
                    checked={selectedScopes.includes(scope)}
                    onChange={() => toggleScope(scope)}
                  />
                  <span className="mono">{scope}</span>
                </label>
              ))}
            </div>
          </div>
          <div className="form-field">
            <label htmlFor="cred-expiry">Expiry (days from now, leave empty for no expiry)</label>
            <input
              id="cred-expiry"
              type="number"
              min={1}
              value={expiryDays}
              onChange={(e) => setExpiryDays(e.target.value)}
            />
          </div>
          <div className="form-actions">
            <button type="button" className="btn" onClick={() => setCreateOpen(false)}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={submitting}>
              {submitting ? 'Generating...' : 'Generate Key'}
            </button>
          </div>
        </form>
      </Modal>

      <ConfirmDialog
        open={actionTarget !== null}
        title={actionTarget?.action === 'revoke' ? 'Revoke API Credential' : 'Rotate API Credential'}
        message={
          actionTarget?.action === 'revoke'
            ? `Revoking ${actionTarget.cred.maskedKey} for ${actionTarget.cred.merchantName} will immediately stop authenticating requests and can break active API integrations using this key.`
            : `Rotating ${actionTarget?.cred.maskedKey} immediately revokes the existing key (no grace period) and generates a new ${actionTarget?.cred.environment} secret shown once.`
        }
        confirmLabel={actionTarget?.action === 'revoke' ? 'Revoke Key' : 'Rotate Key'}
        confirmDanger={actionTarget?.action === 'revoke'}
        loading={submitting}
        onConfirm={() => void handleConfirmAction()}
        onCancel={() => setActionTarget(null)}
      />
    </>
  );
}

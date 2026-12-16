import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import QRCode from 'qrcode';
import {
  Check,
  Copy,
  Download,
  Eye,
  EyeOff,
  KeyRound,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
  ShieldOff,
} from 'lucide-react';
import { Card, ErrorBanner, LoadingSpinner, PageHeader, StatusBadge } from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { authService } from '../../services/api/authService';
import type {
  AdminUserSummaryDto,
  MfaEnrollmentSetupDto,
  MfaStatusDto,
} from '../../types/auth';

export function MfaManagementPage() {
  const { adminUser, mfaEnrollmentRequired, hasRole, logout } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();

  const [status, setStatus] = useState<MfaStatusDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Enrollment state (kept strictly in component memory and cleared on unmount)
  const [enrollmentSetup, setEnrollmentSetup] = useState<MfaEnrollmentSetupDto | null>(null);
  const [qrDataUrl, setQrDataUrl] = useState<string | null>(null);
  const [showManualKey, setShowManualKey] = useState(false);
  const [confirmCode, setConfirmCode] = useState('');
  const [submittingEnroll, setSubmittingEnroll] = useState(false);

  // One-time recovery codes (cleared on unmount or explicit dismiss)
  const [oneTimeRecoveryCodes, setOneTimeRecoveryCodes] = useState<string[] | null>(null);
  const [copiedCodes, setCopiedCodes] = useState(false);

  // Reauthenticated actions (regenerate recovery codes / disable MFA)
  const [actionPassword, setActionPassword] = useState('');
  const [actionCode, setActionCode] = useState('');
  const [actionIsRecovery, setActionIsRecovery] = useState(false);
  const [submittingAction, setSubmittingAction] = useState(false);

  // SuperAdmin recovery reset
  const [adminUsers, setAdminUsers] = useState<AdminUserSummaryDto[]>([]);
  const [resetTargetId, setResetTargetId] = useState('');
  const [resetPassword, setResetPassword] = useState('');
  const [resetTotpCode, setResetTotpCode] = useState('');
  const [resetReason, setResetReason] = useState('');
  const [submittingReset, setSubmittingReset] = useState(false);

  const isSuperAdmin = hasRole('SuperAdmin') && !mfaEnrollmentRequired;

  useEffect(() => {
    return () => {
      setEnrollmentSetup(null);
      setQrDataUrl(null);
      setOneTimeRecoveryCodes(null);
      setActionPassword('');
      setActionCode('');
      setResetPassword('');
      setResetTotpCode('');
    };
  }, []);

  const loadData = useCallback(async () => {
    if (!adminUser) {
      setLoading(false);
      return;
    }

    setLoading(true);
    setError(null);
    try {
      const mfaStatus = await authService.getMfaStatus();
      setStatus(mfaStatus);

      if (isSuperAdmin) {
        const users = await authService.listAdminUsers();
        setAdminUsers(users);
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load MFA status.');
    } finally {
      setLoading(false);
    }
  }, [adminUser, isSuperAdmin]);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  useEffect(() => {
    let active = true;
    if (!enrollmentSetup?.provisioningUri) {
      setQrDataUrl(null);
      return;
    }

    void QRCode.toDataURL(enrollmentSetup.provisioningUri, {
      width: 210,
      margin: 2,
      errorCorrectionLevel: 'M',
    })
      .then((url) => {
        if (active) setQrDataUrl(url);
      })
      .catch(() => {
        if (active) setQrDataUrl(null);
      });

    return () => {
      active = false;
    };
  }, [enrollmentSetup]);

  const handleBeginEnrollment = async () => {
    setError(null);
    setSubmittingEnroll(true);
    setOneTimeRecoveryCodes(null);
    try {
      const setup = await authService.beginMfaEnrollment();
      setEnrollmentSetup(setup);
      setConfirmCode('');
      setShowManualKey(false);
      await loadData();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to initiate MFA enrollment.');
    } finally {
      setSubmittingEnroll(false);
    }
  };

  const handleConfirmEnrollment = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    const trimmed = confirmCode.replace(/\s+/g, '');
    if (!/^\d{6}$/.test(trimmed)) {
      setError('Enter the 6-digit verification code shown in your authenticator app.');
      return;
    }

    setSubmittingEnroll(true);
    try {
      const res = await authService.confirmMfaEnrollment({ code: trimmed });
      setEnrollmentSetup(null);
      setQrDataUrl(null);
      setConfirmCode('');
      setOneTimeRecoveryCodes(res.recoveryCodes);
      setCopiedCodes(false);
      notify('success', 'MFA enabled', 'Store your one-time recovery codes in a secure vault.');
      await loadData();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Invalid verification code.');
    } finally {
      setSubmittingEnroll(false);
    }
  };

  const handleCopyRecoveryCodes = async () => {
    if (!oneTimeRecoveryCodes) return;
    await navigator.clipboard.writeText(oneTimeRecoveryCodes.join('\n'));
    setCopiedCodes(true);
    notify('success', 'Copied', 'Recovery codes copied to clipboard.');
  };

  const handleDownloadRecoveryCodes = () => {
    if (!oneTimeRecoveryCodes || !adminUser) return;
    const body = [
      `Payment Gateway Admin MFA Recovery Codes`,
      `Account: ${adminUser.email}`,
      `Generated: ${new Date().toISOString()}`,
      `Notice: Each code can be used exactly once.`,
      '',
      ...oneTimeRecoveryCodes,
    ].join('\n');

    const blob = new Blob([body], { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `paymentgateway-mfa-recovery-${adminUser.email.replace(/[^a-zA-Z0-9]/g, '_')}.txt`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const handleRegenerateRecovery = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    if (!actionPassword || !actionCode.trim()) {
      setError('Current password and MFA code are required to regenerate recovery codes.');
      return;
    }

    setSubmittingAction(true);
    try {
      const res = await authService.regenerateRecoveryCodes({
        currentPassword: actionPassword,
        code: actionCode.trim(),
        isRecoveryCode: actionIsRecovery,
      });
      setActionPassword('');
      setActionCode('');
      setOneTimeRecoveryCodes(res.recoveryCodes);
      setCopiedCodes(false);
      notify('success', 'Recovery codes rotated', 'Previous recovery codes have been invalidated.');
      await loadData();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to regenerate recovery codes.');
    } finally {
      setSubmittingAction(false);
    }
  };

  const handleDisableMfa = async () => {
    setError(null);
    if (!actionPassword || !actionCode.trim()) {
      setError('Current password and MFA code are required to disable MFA.');
      return;
    }

    setSubmittingAction(true);
    try {
      const msg = await authService.disableMfa({
        currentPassword: actionPassword,
        code: actionCode.trim(),
        isRecoveryCode: actionIsRecovery,
      });
      setActionPassword('');
      setActionCode('');
      setOneTimeRecoveryCodes(null);
      notify('info', 'MFA disabled', msg);
      await loadData();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to disable MFA.');
    } finally {
      setSubmittingAction(false);
    }
  };

  const handleSuperAdminReset = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    if (!resetTargetId) {
      setError('Select a target administrator account.');
      return;
    }
    if (!resetPassword) {
      setError('Enter your SuperAdmin password to confirm MFA recovery reset.');
      return;
    }

    setSubmittingReset(true);
    try {
      const msg = await authService.resetAdminUserMfa(resetTargetId, {
        currentPassword: resetPassword,
        totpCode: resetTotpCode.trim() || undefined,
        reason: resetReason.trim() || undefined,
      });
      setResetPassword('');
      setResetTotpCode('');
      setResetReason('');
      setResetTargetId('');
      notify('success', 'Administrator MFA reset', msg);
      await loadData();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to reset administrator MFA.');
    } finally {
      setSubmittingReset(false);
    }
  };

  if (!adminUser) {
    return (
      <>
        <PageHeader
          title="Security & Multi-Factor Authentication"
          subtitle="Manage TOTP authenticator enrollment and single-use recovery codes."
        />
        <ErrorBanner message="Sign in with an Admin email/password account to manage MFA credentials." />
      </>
    );
  }

  return (
    <>
      <PageHeader
        title="Security & Multi-Factor Authentication"
        subtitle={`Protecting ${adminUser.fullName} (${adminUser.email}) · Role: ${adminUser.role}`}
        actions={
          <button type="button" className="btn btn-sm" onClick={() => void loadData()}>
            <RefreshCw size={14} />
            <span>Refresh Status</span>
          </button>
        }
      />

      {mfaEnrollmentRequired && (
        <div style={{ marginBottom: '16px' }}>
          <ErrorBanner
            title="MFA Enrollment Mandatory for Administrative Access"
            message="Your account signed in with a setup-restricted session. Complete authenticator enrollment below, save your recovery codes, then sign in with MFA to access full administrative endpoints."
          />
        </div>
      )}

      {error && (
        <div style={{ marginBottom: '16px' }}>
          <ErrorBanner message={error} />
        </div>
      )}

      {loading && !status ? (
        <LoadingSpinner label="Loading MFA configuration..." />
      ) : (
        <div style={{ display: 'grid', gap: '20px', maxWidth: '880px' }}>
          {status && (
            <Card title="Two-Factor Authentication Status">
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: '16px', alignItems: 'center', justifyContent: 'space-between' }}>
                <div style={{ display: 'flex', flexDirection: 'column', gap: '6px' }}>
                  <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
                    <StatusBadge
                      label={status.mfaEnabled ? 'MFA Enabled' : 'MFA Disabled'}
                      variant={status.mfaEnabled ? 'success' : status.mfaRequiredForRole ? 'warning' : 'neutral'}
                    />
                    {status.mfaRequiredForRole && (
                      <span className="badge badge-info">Required for {adminUser.role}</span>
                    )}
                  </div>
                  <p style={{ margin: 0, fontSize: '0.88rem', color: 'var(--text-secondary)' }}>
                    Remaining unused recovery codes:{' '}
                    <strong className="mono">{status.remainingRecoveryCodesCount}</strong>
                    {status.mfaEnabledAtUtc && (
                      <> · Enrolled {new Date(status.mfaEnabledAtUtc).toLocaleString()}</>
                    )}
                  </p>
                </div>

                {!status.mfaEnabled && !enrollmentSetup && (
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={submittingEnroll}
                    onClick={() => void handleBeginEnrollment()}
                  >
                    <ShieldCheck size={15} />
                    <span>{submittingEnroll ? 'Generating Secret...' : 'Enable Two-Factor Authentication'}</span>
                  </button>
                )}
              </div>
            </Card>
          )}

          {enrollmentSetup && (
            <Card title="Complete Authenticator Setup">
              <div style={{ display: 'grid', gap: '16px' }}>
                <p style={{ margin: 0, fontSize: '0.9rem', color: 'var(--text-secondary)' }}>
                  Scan this QR code locally in Microsoft Authenticator, Google Authenticator, or any RFC 6238 TOTP app,
                  then enter the generated 6-digit code to activate MFA. Setup expires at{' '}
                  <span className="mono">{new Date(enrollmentSetup.expiresAtUtc).toLocaleTimeString()}</span>.
                  Ensure your authenticator device&apos;s clock is synchronized to accurate UTC time (30-second step window).
                </p>

                <div style={{ display: 'flex', flexWrap: 'wrap', gap: '20px', alignItems: 'center' }}>
                  {qrDataUrl && (
                    <div style={{ padding: '10px', background: '#fff', borderRadius: '8px', border: '1px solid var(--border-subtle)' }}>
                      <img src={qrDataUrl} alt="MFA TOTP QR Code" width={190} height={190} />
                    </div>
                  )}

                  <div style={{ display: 'flex', flexDirection: 'column', gap: '8px', flex: 1, minWidth: '240px' }}>
                    <div style={{ fontSize: '0.85rem', color: 'var(--text-secondary)' }}>
                      Issuer: <strong className="mono">{enrollmentSetup.issuer}</strong> · Account:{' '}
                      <strong className="mono">{enrollmentSetup.accountEmail}</strong>
                    </div>

                    <div style={{ display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => setShowManualKey((prev) => !prev)}
                      >
                        {showManualKey ? <EyeOff size={14} /> : <Eye size={14} />}
                        <span>{showManualKey ? 'Hide Manual Key' : 'Show Manual Key'}</span>
                      </button>
                      {showManualKey && (
                        <>
                          <code className="mono code-pill" data-testid="manual-totp-secret">
                            {enrollmentSetup.manualEntryKey}
                          </code>
                          <button
                            type="button"
                            className="btn btn-sm"
                            onClick={() => void navigator.clipboard.writeText(enrollmentSetup.manualEntryKey)}
                          >
                            <Copy size={13} />
                            <span>Copy Key</span>
                          </button>
                        </>
                      )}
                    </div>
                  </div>
                </div>

                <form onSubmit={handleConfirmEnrollment} className="stack-form" style={{ maxWidth: '340px' }}>
                  <div className="form-field">
                    <label htmlFor="confirm-totp-code">Verification Code (6 digits)</label>
                    <input
                      id="confirm-totp-code"
                      type="text"
                      inputMode="numeric"
                      className="input-control mono"
                      value={confirmCode}
                      onChange={(e) => setConfirmCode(e.target.value)}
                      placeholder="123456"
                    />
                  </div>
                  <button type="submit" className="btn btn-primary" disabled={submittingEnroll}>
                    <ShieldCheck size={15} />
                    <span>{submittingEnroll ? 'Activating...' : 'Verify & Enable MFA'}</span>
                  </button>
                </form>
              </div>
            </Card>
          )}

          {oneTimeRecoveryCodes && (
            <Card title="Save Your One-Time Recovery Codes">
              <div style={{ display: 'grid', gap: '12px' }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: '8px', color: 'var(--warning-text)' }}>
                  <ShieldAlert size={18} />
                  <strong>
                    These recovery codes are shown once. Save them securely before leaving this page.
                  </strong>
                </div>

                <div
                  data-testid="recovery-codes-list"
                  style={{
                    display: 'grid',
                    gridTemplateColumns: 'repeat(auto-fill, minmax(170px, 1fr))',
                    gap: '8px',
                    padding: '12px',
                    background: 'var(--surface-subtle)',
                    borderRadius: '8px',
                  }}
                >
                  {oneTimeRecoveryCodes.map((code) => (
                    <code key={code} className="mono code-pill" style={{ textAlign: 'center' }}>
                      {code}
                    </code>
                  ))}
                </div>

                <div style={{ display: 'flex', gap: '10px', flexWrap: 'wrap' }}>
                  <button type="button" className="btn btn-sm" onClick={() => void handleCopyRecoveryCodes()}>
                    {copiedCodes ? <Check size={14} /> : <Copy size={14} />}
                    <span>{copiedCodes ? 'Copied' : 'Copy All Codes'}</span>
                  </button>
                  <button type="button" className="btn btn-sm" onClick={handleDownloadRecoveryCodes}>
                    <Download size={14} />
                    <span>Download .txt</span>
                  </button>
                  {mfaEnrollmentRequired && (
                    <button
                      type="button"
                      className="btn btn-primary btn-sm"
                      onClick={() => {
                        setOneTimeRecoveryCodes(null);
                        logout();
                        navigate('/login', { replace: true });
                      }}
                    >
                      <span>Continue to Full MFA Sign-In</span>
                    </button>
                  )}
                  <button
                    type="button"
                    className="btn btn-sm"
                    onClick={() => setOneTimeRecoveryCodes(null)}
                  >
                    Dismiss Codes
                  </button>
                </div>
              </div>
            </Card>
          )}

          {status?.mfaEnabled && !mfaEnrollmentRequired && (
            <Card title="Manage Recovery Codes & MFA Security">
              <form onSubmit={handleRegenerateRecovery} className="stack-form" style={{ maxWidth: '480px' }}>
                <p style={{ margin: 0, fontSize: '0.86rem', color: 'var(--text-secondary)' }}>
                  Regenerating recovery codes immediately invalidates all previously issued backup codes.
                  Both your current password and a valid second-factor code are required.
                </p>

                <div className="form-field">
                  <label htmlFor="mfa-action-password">Current Password</label>
                  <input
                    id="mfa-action-password"
                    type="password"
                    className="input-control"
                    value={actionPassword}
                    onChange={(e) => setActionPassword(e.target.value)}
                  />
                </div>

                <div className="form-field">
                  <label htmlFor="mfa-action-code">
                    {actionIsRecovery ? 'Recovery Code' : 'Authenticator Code (6 digits)'}
                  </label>
                  <input
                    id="mfa-action-code"
                    type="text"
                    className="input-control mono"
                    value={actionCode}
                    onChange={(e) => setActionCode(e.target.value)}
                    placeholder={actionIsRecovery ? 'ABCD-EFGH-JKLM' : '123456'}
                  />
                </div>

                <label style={{ display: 'flex', alignItems: 'center', gap: '8px', fontSize: '0.84rem' }}>
                  <input
                    type="checkbox"
                    checked={actionIsRecovery}
                    onChange={(e) => setActionIsRecovery(e.target.checked)}
                  />
                  <span>Verify with a backup recovery code instead of TOTP</span>
                </label>

                <div style={{ display: 'flex', gap: '10px', flexWrap: 'wrap' }}>
                  <button type="submit" className="btn btn-primary" disabled={submittingAction}>
                    <KeyRound size={15} />
                    <span>{submittingAction ? 'Processing...' : 'Regenerate Recovery Codes'}</span>
                  </button>
                  <button
                    type="button"
                    className="btn btn-danger"
                    disabled={submittingAction}
                    onClick={() => void handleDisableMfa()}
                  >
                    <ShieldOff size={15} />
                    <span>Disable MFA</span>
                  </button>
                </div>
              </form>
            </Card>
          )}

          {isSuperAdmin && (
            <Card title="SuperAdmin MFA Recovery Reset">
              <form onSubmit={handleSuperAdminReset} className="stack-form" style={{ maxWidth: '520px' }}>
                <p style={{ margin: 0, fontSize: '0.86rem', color: 'var(--text-secondary)' }}>
                  Reset an administrator&apos;s lost MFA authenticator device and revoke their active sessions.
                  Every reset is strictly audited and sends a security notification email.
                </p>

                <div className="form-field">
                  <label htmlFor="reset-target-user">Target Administrator</label>
                  <select
                    id="reset-target-user"
                    className="input-control"
                    value={resetTargetId}
                    onChange={(e) => setResetTargetId(e.target.value)}
                  >
                    <option value="">Select administrator account...</option>
                    {adminUsers
                      .filter((u) => u.id !== adminUser.id)
                      .map((u) => (
                        <option key={u.id} value={u.id}>
                          {u.fullName} ({u.email}) · {u.role} · {u.mfaEnabled ? 'MFA Active' : 'MFA Off'}
                        </option>
                      ))}
                  </select>
                </div>

                <div className="form-field">
                  <label htmlFor="reset-superadmin-password">Your SuperAdmin Password</label>
                  <input
                    id="reset-superadmin-password"
                    type="password"
                    className="input-control"
                    value={resetPassword}
                    onChange={(e) => setResetPassword(e.target.value)}
                  />
                </div>

                <div className="form-field">
                  <label htmlFor="reset-superadmin-totp">Your TOTP Code (required if MFA enabled)</label>
                  <input
                    id="reset-superadmin-totp"
                    type="text"
                    inputMode="numeric"
                    className="input-control mono"
                    value={resetTotpCode}
                    onChange={(e) => setResetTotpCode(e.target.value)}
                    placeholder="Optional unless SuperAdmin MFA is active"
                  />
                </div>

                <div className="form-field">
                  <label htmlFor="reset-reason">Recovery Reset Reason</label>
                  <input
                    id="reset-reason"
                    type="text"
                    className="input-control"
                    value={resetReason}
                    onChange={(e) => setResetReason(e.target.value)}
                    placeholder="e.g., Lost authenticator hardware device"
                  />
                </div>

                <button type="submit" className="btn btn-danger" disabled={submittingReset}>
                  <ShieldAlert size={15} />
                  <span>{submittingReset ? 'Resetting MFA...' : 'Reset Target Administrator MFA'}</span>
                </button>
              </form>
            </Card>
          )}
        </div>
      )}
    </>
  );
}

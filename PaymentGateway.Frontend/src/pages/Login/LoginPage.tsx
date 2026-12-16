import { useState, type FormEvent } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { Eye, EyeOff, KeyRound, Lock, ShieldCheck, UserCheck } from 'lucide-react';
import { ErrorBanner } from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { ApiError } from '../../services/api/apiErrorHandler';

type LoginMode = 'password' | 'merchant' | 'provisioning';

export function LoginPage() {
  const {
    submitAdminPasswordLogin,
    verifyMfaChallenge,
    pendingMfaChallenge,
    clearPendingMfaChallenge,
    loginAdmin,
    loginMerchant,
    isAdmin,
    isMerchant,
    adminUser,
  } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();
  const location = useLocation();
  const requestedFrom = (location.state as { from?: string } | null)?.from;
  const from =
    requestedFrom && requestedFrom !== '/login' ? requestedFrom : '/admin/dashboard';

  const [mode, setMode] = useState<LoginMode>('password');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [mfaCode, setMfaCode] = useState('');
  const [useRecoveryCode, setUseRecoveryCode] = useState(false);
  const [credentialInput, setCredentialInput] = useState('');
  const [showSecret, setShowSecret] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleMfaSubmit = async (e: FormEvent) => {
    e.preventDefault();
    if (!pendingMfaChallenge) return;
    setError(null);

    const trimmedCode = mfaCode.trim();
    if (!trimmedCode) {
      setError(useRecoveryCode ? 'Enter one of your recovery codes.' : 'Enter your 6-digit authenticator code.');
      return;
    }
    if (!useRecoveryCode && !/^\d{6}$/.test(trimmedCode)) {
      setError('Authenticator code must be 6 digits.');
      return;
    }

    setSubmitting(true);
    try {
      const loggedInUser = await verifyMfaChallenge(
        pendingMfaChallenge.challengeToken,
        trimmedCode,
        useRecoveryCode,
      );
      setMfaCode('');
      setUseRecoveryCode(false);

      if (loggedInUser.mustChangePassword) {
        notify('warning', 'Password update required', 'Please update your temporary password before continuing.');
        navigate('/admin/change-password', { replace: true });
        return;
      }

      notify('success', 'Signed in', `Welcome back, ${loggedInUser.fullName} (${loggedInUser.role}).`);
      navigate(from, { replace: true });
    } catch (err) {
      if (err instanceof ApiError) {
        setError(err.message);
      } else {
        setError(err instanceof Error ? err.message : 'MFA verification failed.');
      }
    } finally {
      setSubmitting(false);
    }
  };

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);

    if (mode === 'password') {
      const trimmedEmail = email.trim();
      if (!trimmedEmail || !trimmedEmail.includes('@')) {
        setError('Enter a valid administrator email address.');
        return;
      }
      if (!password) {
        setError('Enter your password.');
        return;
      }

      setSubmitting(true);
      try {
        const result = await submitAdminPasswordLogin(trimmedEmail, password);
        setPassword('');
        setShowSecret(false);

        if (result.requiresMfa) {
          setMfaCode('');
          setUseRecoveryCode(false);
          notify('info', 'Verification required', 'Enter the 6-digit code from your authenticator app or a recovery code.');
          return;
        }

        if (result.mfaEnrollmentRequired) {
          notify('warning', 'MFA enrollment required', 'Enroll two-factor authentication before accessing administrative tools.');
          navigate('/admin/mfa', { replace: true });
          return;
        }

        const loggedInUser = result.user;
        if (loggedInUser.mustChangePassword) {
          notify('warning', 'Password update required', 'Please update your temporary password before continuing.');
          navigate('/admin/change-password', { replace: true });
          return;
        }

        notify('success', 'Signed in', `Welcome back, ${loggedInUser.fullName} (${loggedInUser.role}).`);
        navigate(from, { replace: true });
      } catch (err) {
        if (err instanceof ApiError) {
          setError(err.isUnauthorized ? `Invalid or locked credentials: ${err.message}` : err.message);
        } else {
          setError(err instanceof Error ? err.message : 'Authentication failed.');
        }
      } finally {
        setSubmitting(false);
      }
      return;
    }

    const trimmed = credentialInput.trim();
    if (!trimmed) {
      setError(
        mode === 'provisioning'
          ? 'Enter an Admin Provisioning Key.'
          : 'Enter a Merchant API Key.',
      );
      return;
    }

    if (trimmed.length < 4) {
      setError('Credential format is too short.');
      return;
    }

    setSubmitting(true);
    try {
      if (mode === 'provisioning') {
        await loginAdmin(trimmed);
        notify('success', 'Admin provisioning verified', 'Authenticated via X-Admin-Key.');
      } else {
        await loginMerchant(trimmed);
        notify('success', 'Merchant session verified', 'Authenticated against /api/v1/merchant/me.');
      }
      setCredentialInput('');
      setShowSecret(false);
      navigate(from, { replace: true });
    } catch (err) {
      if (err instanceof ApiError) {
        if (err.isUnauthorized) {
          setError(`Invalid or expired credentials: ${err.message}`);
        } else if (err.isForbidden) {
          setError(`Access forbidden: ${err.message}`);
        } else {
          setError(err.message);
        }
      } else {
        setError(err instanceof Error ? err.message : 'Authentication failed.');
      }
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="login-shell">
      <div className="login-card">
        <div className="login-header">
          <div
            className="brand-mark"
            style={{ width: '42px', height: '42px', fontSize: '1.05rem' }}
          >
            PG
          </div>
          <div>
            <h1 style={{ margin: 0, fontSize: '1.35rem' }}>Payment Gateway Console</h1>
            <p
              style={{
                margin: '4px 0 0',
                color: 'var(--text-secondary)',
                fontSize: '0.88rem',
              }}
            >
              Sign in with your Administrator account or verify a Merchant API credential.
            </p>
          </div>
        </div>

        <div className="tab-strip" role="tablist" aria-label="Authentication mode">
          <button
            type="button"
            role="tab"
            aria-selected={mode === 'password'}
            className={`tab-btn ${mode === 'password' ? 'active' : ''}`}
            onClick={() => {
              setMode('password');
              setError(null);
              setShowSecret(false);
            }}
          >
            <UserCheck size={15} />
            <span>Admin Account</span>
            {adminUser && <span className="badge badge-success">Active</span>}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={mode === 'merchant'}
            className={`tab-btn ${mode === 'merchant' ? 'active' : ''}`}
            onClick={() => {
              setMode('merchant');
              setError(null);
              setShowSecret(false);
            }}
          >
            <KeyRound size={15} />
            <span>Merchant API Key</span>
            {isMerchant && <span className="badge badge-success">Active</span>}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={mode === 'provisioning'}
            className={`tab-btn ${mode === 'provisioning' ? 'active' : ''}`}
            onClick={() => {
              setMode('provisioning');
              setError(null);
              setShowSecret(false);
            }}
          >
            <ShieldCheck size={15} />
            <span>Provisioning Key</span>
            {isAdmin && !adminUser && <span className="badge badge-success">Active</span>}
          </button>
        </div>

        {error && <ErrorBanner title="Authentication rejected" message={error} />}

        {mode === 'password' && pendingMfaChallenge ? (
          <form onSubmit={handleMfaSubmit} className="stack-form" noValidate>
            <div className="card" style={{ padding: '12px', background: 'var(--surface-subtle)' }}>
              <div style={{ fontWeight: 600, marginBottom: '4px' }}>Two-Factor Verification Required</div>
              <p style={{ margin: 0, fontSize: '0.84rem', color: 'var(--text-secondary)' }}>
                Signed in as <code className="mono">{pendingMfaChallenge.email}</code>. Enter your{' '}
                {useRecoveryCode ? 'single-use backup recovery code' : '6-digit TOTP code'}.
              </p>
            </div>

            <div className="form-field">
              <label htmlFor="mfa-code-input">
                {useRecoveryCode ? 'Recovery Code (XXXX-XXXX-XXXX)' : 'Authenticator Code (6 digits)'}
              </label>
              <input
                id="mfa-code-input"
                type="text"
                inputMode={useRecoveryCode ? 'text' : 'numeric'}
                autoComplete="one-time-code"
                className="input-control mono"
                value={mfaCode}
                onChange={(e) => setMfaCode(e.target.value)}
                placeholder={useRecoveryCode ? 'ABCD-EFGH-JKLM' : '123456'}
              />
            </div>

            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px', flexWrap: 'wrap' }}>
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => {
                  setUseRecoveryCode((prev) => !prev);
                  setMfaCode('');
                  setError(null);
                }}
              >
                {useRecoveryCode ? 'Use Authenticator App Code' : 'Use a Recovery Code'}
              </button>
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => {
                  clearPendingMfaChallenge();
                  setMfaCode('');
                  setError(null);
                }}
              >
                Start Over
              </button>
            </div>

            <button type="submit" className="btn btn-primary" disabled={submitting}>
              <ShieldCheck size={15} />
              <span>{submitting ? 'Verifying Code...' : 'Verify & Complete Sign In'}</span>
            </button>
          </form>
        ) : (
        <form onSubmit={handleSubmit} className="stack-form" noValidate>
          {mode === 'password' ? (
            <>
              <div className="form-field">
                <label htmlFor="email-input">Administrator Email</label>
                <input
                  id="email-input"
                  type="email"
                  className="input-control"
                  autoComplete="email"
                  value={email}
                  onChange={(e) => setEmail(e.target.value)}
                  placeholder="admin@gateway.example"
                />
              </div>

              <div className="form-field">
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                  <label htmlFor="password-input">Password</label>
                  <Link to="/forgot-password" style={{ fontSize: '0.8rem', color: 'var(--brand-primary)' }}>
                    Forgot password?
                  </Link>
                </div>
                <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
                  <input
                    id="password-input"
                    type={showSecret ? 'text' : 'password'}
                    className="input-control"
                    style={{ flex: 1 }}
                    autoComplete="current-password"
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    placeholder="Enter your administrator password"
                  />
                  <button
                    type="button"
                    className="btn btn-sm"
                    onClick={() => setShowSecret((prev) => !prev)}
                    aria-label={showSecret ? 'Hide password' : 'Show password'}
                  >
                    {showSecret ? <EyeOff size={15} /> : <Eye size={15} />}
                  </button>
                </div>
              </div>
            </>
          ) : (
            <div className="form-field">
              <label htmlFor="credential-input">
                {mode === 'provisioning'
                  ? 'Admin Provisioning Key (X-Admin-Key)'
                  : 'Merchant API Key (Bearer)'}
              </label>
              <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
                <input
                  id="credential-input"
                  type={showSecret ? 'text' : 'password'}
                  className="input-control"
                  style={{ flex: 1 }}
                  autoComplete="off"
                  value={credentialInput}
                  onChange={(e) => setCredentialInput(e.target.value)}
                  placeholder={
                    mode === 'provisioning'
                      ? 'Enter configured AdminAuth__ProvisioningKey'
                      : 'pg_test_xxxxxxxxxxxx.yyyyyyyy...'
                  }
                />
                <button
                  type="button"
                  className="btn btn-sm"
                  onClick={() => setShowSecret((prev) => !prev)}
                  aria-label={showSecret ? 'Hide credential' : 'Show credential'}
                >
                  {showSecret ? <EyeOff size={15} /> : <Eye size={15} />}
                </button>
              </div>
            </div>
          )}

          <button type="submit" className="btn btn-primary" disabled={submitting}>
            <Lock size={15} />
            <span>{submitting ? 'Verifying...' : 'Sign In'}</span>
          </button>
        </form>
        )}

        <p
          style={{
            margin: '14px 0 0',
            fontSize: '0.78rem',
            color: 'var(--text-muted)',
            lineHeight: 1.5,
          }}
        >
          Security notice: JWT access tokens stay strictly in memory while refresh tokens use{' '}
          <code className="mono">HttpOnly</code> <code className="mono">SameSite=Strict</code> cookies
          with CSRF validation. Passwords and refresh tokens are never placed in{' '}
          <code className="mono">localStorage</code>.
        </p>
      </div>
    </div>
  );
}

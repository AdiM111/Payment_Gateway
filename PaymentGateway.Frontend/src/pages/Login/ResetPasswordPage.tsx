import { useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { ArrowLeft, Eye, EyeOff, KeyRound } from 'lucide-react';
import { ErrorBanner } from '../../components/common';
import { useToast } from '../../contexts/ToastContext';
import { authService } from '../../services/api/authService';

function validateStrongPassword(password: string): string | null {
  if (password.length < 12) return 'Password must be at least 12 characters long.';
  if (!/[A-Z]/.test(password)) return 'Password must include an uppercase letter.';
  if (!/[a-z]/.test(password)) return 'Password must include a lowercase letter.';
  if (!/[0-9]/.test(password)) return 'Password must include a digit.';
  if (!/[^A-Za-z0-9]/.test(password)) return 'Password must include a special character.';
  return null;
}

export function ResetPasswordPage() {
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const { notify } = useToast();

  const [token, setToken] = useState(searchParams.get('token') ?? '');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (searchParams.has('token')) {
      window.history.replaceState({}, '', '/reset-password');
    }
  }, [searchParams]);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);

    if (!token.trim()) {
      setError('Password reset token is required.');
      return;
    }

    const policyError = validateStrongPassword(newPassword);
    if (policyError) {
      setError(policyError);
      return;
    }

    if (newPassword !== confirmPassword) {
      setError('Password confirmation does not match.');
      return;
    }

    setSubmitting(true);
    try {
      const msg = await authService.resetPassword({ token: token.trim(), newPassword });
      setNewPassword('');
      setConfirmPassword('');
      notify('success', 'Password reset', msg);
      navigate('/login', { replace: true });
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to reset password.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="login-shell">
      <div className="login-card">
        <div className="login-header">
          <div className="brand-mark" style={{ width: '40px', height: '40px' }}>PG</div>
          <div>
            <h1 style={{ margin: 0, fontSize: '1.25rem' }}>Complete Password Reset</h1>
            <p style={{ margin: '4px 0 0', color: 'var(--text-secondary)', fontSize: '0.86rem' }}>
              Set a strong new password (12+ chars, upper/lower/digit/symbol).
            </p>
          </div>
        </div>

        {error && <ErrorBanner message={error} />}

        <form onSubmit={handleSubmit} className="stack-form" noValidate>
          <div className="form-field">
            <label htmlFor="reset-token">Reset Token</label>
            <input
              id="reset-token"
              className="input-control mono"
              value={token}
              onChange={(e) => setToken(e.target.value)}
              placeholder="Paste single-use reset token"
            />
          </div>

          <div className="form-field">
            <label htmlFor="reset-new-password">New Password</label>
            <div style={{ display: 'flex', gap: '8px' }}>
              <input
                id="reset-new-password"
                type={showPassword ? 'text' : 'password'}
                className="input-control"
                style={{ flex: 1 }}
                value={newPassword}
                onChange={(e) => setNewPassword(e.target.value)}
              />
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => setShowPassword((prev) => !prev)}
                aria-label={showPassword ? 'Hide password' : 'Show password'}
              >
                {showPassword ? <EyeOff size={15} /> : <Eye size={15} />}
              </button>
            </div>
          </div>

          <div className="form-field">
            <label htmlFor="reset-confirm-password">Confirm New Password</label>
            <input
              id="reset-confirm-password"
              type={showPassword ? 'text' : 'password'}
              className="input-control"
              value={confirmPassword}
              onChange={(e) => setConfirmPassword(e.target.value)}
            />
          </div>

          <button type="submit" className="btn btn-primary" disabled={submitting}>
            <KeyRound size={15} />
            <span>{submitting ? 'Resetting...' : 'Reset Password'}</span>
          </button>
        </form>

        <div style={{ marginTop: '14px' }}>
          <Link to="/login" style={{ display: 'inline-flex', alignItems: 'center', gap: '6px', fontSize: '0.85rem' }}>
            <ArrowLeft size={14} />
            <span>Back to Sign In</span>
          </Link>
        </div>
      </div>
    </div>
  );
}

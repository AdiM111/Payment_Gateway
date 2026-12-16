import { useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { ArrowLeft, Mail } from 'lucide-react';
import { ErrorBanner } from '../../components/common';
import { authService } from '../../services/api/authService';

export function ForgotPasswordPage() {
  const [email, setEmail] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [confirmation, setConfirmation] = useState<string | null>(null);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    setConfirmation(null);

    const trimmed = email.trim();
    if (!trimmed || !trimmed.includes('@')) {
      setError('Enter a valid email address.');
      return;
    }

    setSubmitting(true);
    try {
      const msg = await authService.forgotPassword({ email: trimmed });
      setConfirmation(msg);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to process reset request.');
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
            <h1 style={{ margin: 0, fontSize: '1.25rem' }}>Reset Administrator Password</h1>
            <p style={{ margin: '4px 0 0', color: 'var(--text-secondary)', fontSize: '0.86rem' }}>
              Request a single-use password reset token.
            </p>
          </div>
        </div>

        {error && <ErrorBanner message={error} />}

        {confirmation ? (
          <div className="card" style={{ padding: '14px', background: 'var(--surface-subtle)' }}>
            <p style={{ margin: '0 0 10px', fontSize: '0.9rem' }}>{confirmation}</p>
            <div style={{ display: 'flex', gap: '10px', flexWrap: 'wrap' }}>
              <Link to="/reset-password" className="btn btn-primary btn-sm">
                Enter Reset Token
              </Link>
              <Link to="/login" className="btn btn-sm">
                Back to Sign In
              </Link>
            </div>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="stack-form" noValidate>
            <div className="form-field">
              <label htmlFor="forgot-email">Administrator Email</label>
              <input
                id="forgot-email"
                type="email"
                className="input-control"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                placeholder="admin@gateway.example"
              />
            </div>

            <button type="submit" className="btn btn-primary" disabled={submitting}>
              <Mail size={15} />
              <span>{submitting ? 'Sending...' : 'Request Reset Token'}</span>
            </button>
          </form>
        )}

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

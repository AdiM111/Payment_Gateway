import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { Eye, EyeOff, KeyRound } from 'lucide-react';
import { Card, ErrorBanner, PageHeader } from '../../components/common';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../contexts/ToastContext';
import { authService } from '../../services/api/authService';

function validateStrongPassword(password: string): string | null {
  if (password.length < 12) return 'New password must be at least 12 characters long.';
  if (!/[A-Z]/.test(password)) return 'New password must include an uppercase letter.';
  if (!/[a-z]/.test(password)) return 'New password must include a lowercase letter.';
  if (!/[0-9]/.test(password)) return 'New password must include a digit.';
  if (!/[^A-Za-z0-9]/.test(password)) return 'New password must include a special character.';
  return null;
}

export function ChangePasswordPage() {
  const { adminUser, logout } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();

  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [showPasswords, setShowPasswords] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);

    if (!currentPassword) {
      setError('Current password is required.');
      return;
    }

    const policyError = validateStrongPassword(newPassword);
    if (policyError) {
      setError(policyError);
      return;
    }

    if (newPassword === currentPassword) {
      setError('New password must differ from current password.');
      return;
    }

    if (newPassword !== confirmPassword) {
      setError('Password confirmation does not match.');
      return;
    }

    setSubmitting(true);
    try {
      const msg = await authService.changePassword({ currentPassword, newPassword });
      setCurrentPassword('');
      setNewPassword('');
      setConfirmPassword('');
      notify('success', 'Password changed', msg);
      logout();
      navigate('/login', { replace: true });
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to update password.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Change Administrator Password"
        subtitle={
          adminUser
            ? `Updating credentials for ${adminUser.fullName} (${adminUser.email}). Existing refresh sessions will be revoked.`
            : 'Password changes apply to email/password Admin accounts.'
        }
      />

      <div style={{ maxWidth: '520px' }}>
        <Card>
          {!adminUser ? (
            <ErrorBanner message="Sign in with an Admin email/password account to change your password." />
          ) : (
            <form onSubmit={handleSubmit} className="stack-form" noValidate>
              {error && <ErrorBanner message={error} />}

              <div className="form-field">
                <label htmlFor="current-password">Current Password</label>
                <div style={{ display: 'flex', gap: '8px' }}>
                  <input
                    id="current-password"
                    type={showPasswords ? 'text' : 'password'}
                    className="input-control"
                    style={{ flex: 1 }}
                    value={currentPassword}
                    onChange={(e) => setCurrentPassword(e.target.value)}
                  />
                  <button
                    type="button"
                    className="btn btn-sm"
                    onClick={() => setShowPasswords((prev) => !prev)}
                    aria-label={showPasswords ? 'Hide passwords' : 'Show passwords'}
                  >
                    {showPasswords ? <EyeOff size={15} /> : <Eye size={15} />}
                  </button>
                </div>
              </div>

              <div className="form-field">
                <label htmlFor="new-password">New Password</label>
                <input
                  id="new-password"
                  type={showPasswords ? 'text' : 'password'}
                  className="input-control"
                  value={newPassword}
                  onChange={(e) => setNewPassword(e.target.value)}
                />
              </div>

              <div className="form-field">
                <label htmlFor="confirm-new-password">Confirm New Password</label>
                <input
                  id="confirm-new-password"
                  type={showPasswords ? 'text' : 'password'}
                  className="input-control"
                  value={confirmPassword}
                  onChange={(e) => setConfirmPassword(e.target.value)}
                />
              </div>

              <button type="submit" className="btn btn-primary" disabled={submitting}>
                <KeyRound size={15} />
                <span>{submitting ? 'Updating...' : 'Update Password'}</span>
              </button>
            </form>
          )}
        </Card>
      </div>
    </>
  );
}

import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import type { ReactNode } from 'react';
import { ShieldAlert } from 'lucide-react';
import { useAuth } from '../contexts/AuthContext';
import { LoadingSpinner } from '../components/common';
import type { BackendRole } from '../services/api/authService';

interface ProtectedRouteProps {
  children: ReactNode;
  requiredRoles?: BackendRole[];
  requiredPermissions?: string[];
  requiredScopes?: string[];
  allowEitherRoleOrScope?: boolean;
}

export function ProtectedRoute({
  children,
  requiredRoles,
  requiredPermissions,
  requiredScopes,
  allowEitherRoleOrScope = false,
}: ProtectedRouteProps) {
  const { isAuthenticated, isLoading, mfaEnrollmentRequired, hasRole, hasPermission, hasScope } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();

  if (isLoading) {
    return (
      <div style={{ padding: '48px', display: 'flex', justifyContent: 'center' }}>
        <LoadingSpinner label="Verifying authentication session..." />
      </div>
    );
  }

  if (!isAuthenticated) {
    return <Navigate to="/login" state={{ from: location.pathname }} replace />;
  }

  if (
    mfaEnrollmentRequired &&
    location.pathname !== '/admin/mfa' &&
    location.pathname !== '/admin/change-password'
  ) {
    return <Navigate to="/admin/mfa" replace />;
  }

  const roleAllowed =
    !requiredRoles || requiredRoles.length === 0 || requiredRoles.some((r) => hasRole(r));
  const permissionAllowed =
    !requiredPermissions ||
    requiredPermissions.length === 0 ||
    requiredPermissions.some((p) => hasPermission(p));
  const scopeAllowed =
    !requiredScopes || requiredScopes.length === 0 || requiredScopes.some((s) => hasScope(s));

  const adminCheckPassed = roleAllowed && permissionAllowed;
  const authorized = allowEitherRoleOrScope
    ? adminCheckPassed || scopeAllowed
    : adminCheckPassed && scopeAllowed;

  if (!authorized) {
    return (
      <div className="page-content">
        <section className="card" role="alert" aria-label="403 Forbidden">
          <div className="card-body" style={{ display: 'flex', flexDirection: 'column', gap: '12px' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '10px', color: 'var(--danger-text)' }}>
              <ShieldAlert size={20} />
              <h1 className="page-title" style={{ margin: 0, fontSize: '1.2rem' }}>
                403 Forbidden — Insufficient Backend Permissions
              </h1>
            </div>
            <p style={{ margin: 0, color: 'var(--text-secondary)', fontSize: '0.92rem' }}>
              Your authenticated session does not satisfy the backend authorization policy for{' '}
              <code className="mono code-pill">{location.pathname}</code>.
            </p>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px' }}>
              {requiredRoles && requiredRoles.length > 0 && (
                <span className="badge badge-neutral">
                  Required Role: {requiredRoles.join(' or ')}
                </span>
              )}
              {requiredPermissions && requiredPermissions.length > 0 && (
                <span className="badge badge-neutral">
                  Required Permission: {requiredPermissions.join(' or ')}
                </span>
              )}
              {requiredScopes && requiredScopes.length > 0 && (
                <span className="badge badge-neutral">
                  Required Scope: {requiredScopes.join(' or ')}
                </span>
              )}
            </div>
            <div className="row-actions" style={{ marginTop: '6px' }}>
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => navigate('/admin/dashboard')}
              >
                Return to Dashboard
              </button>
              <button type="button" className="btn" onClick={() => navigate('/login')}>
                Add / Switch Credential
              </button>
            </div>
          </div>
        </section>
      </div>
    );
  }

  return <>{children}</>;
}

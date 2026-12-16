import { useState, type FormEvent } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { KeyRound, LogOut, Menu, Search, ShieldCheck, UserCheck } from 'lucide-react';
import { useAuth } from '../../contexts/AuthContext';
import { StatusBadge } from '../common';

interface TopbarProps {
  onOpenSidebar: () => void;
  apiHealthy: boolean | null;
}

const ROUTE_TITLES: Record<string, string> = {
  '/admin/dashboard': 'Dashboard',
  '/admin/merchants': 'Merchants',
  '/admin/payments': 'Payments',
  '/admin/transactions': 'Transactions',
  '/admin/refunds': 'Refunds',
  '/admin/webhooks': 'Webhooks',
  '/admin/api-credentials': 'API Credentials',
  '/admin/change-password': 'Change Password',
  '/admin/mfa': 'Security & MFA',
  '/admin/logs': 'Logs & Monitoring',
};

export function Topbar({ onOpenSidebar, apiHealthy }: TopbarProps) {
  const { isAdmin, adminUser, isMerchant, merchantProfile, logout } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const [quickQuery, setQuickQuery] = useState('');

  const pageTitle =
    ROUTE_TITLES[location.pathname] ??
    (location.pathname.startsWith('/admin/merchants')
      ? 'Merchants'
      : location.pathname.startsWith('/admin/payments')
        ? 'Payments'
        : location.pathname.startsWith('/admin/refunds')
          ? 'Refunds'
          : location.pathname.startsWith('/admin/webhooks')
            ? 'Webhooks'
            : location.pathname.startsWith('/admin/api-credentials')
              ? 'API Credentials'
              : location.pathname.startsWith('/admin/logs/audit') || location.pathname.startsWith('/admin/audit-logs')
                ? 'Audit Logs'
                : location.pathname.startsWith('/admin/logs/outbox') || location.pathname.startsWith('/admin/outbox')
                  ? 'Outbox Monitoring'
                  : location.pathname.startsWith('/admin/logs/reconciliation') || location.pathname.startsWith('/admin/reconciliation')
                    ? 'Reconciliation'
                    : location.pathname.startsWith('/admin/logs') || location.pathname.startsWith('/admin/system-monitoring')
                      ? 'System & Worker Monitoring'
                      : 'Payment Gateway');

  const handleQuickSearch = (e: FormEvent) => {
    e.preventDefault();
    const q = quickQuery.trim();
    if (!q) return;

    if (q.startsWith('mrc_')) {
      navigate(`/admin/merchants?search=${encodeURIComponent(q)}`);
    } else if (q.startsWith('ref_')) {
      navigate(`/admin/refunds?refundId=${encodeURIComponent(q)}`);
    } else {
      navigate(`/admin/payments?merchantReference=${encodeURIComponent(q)}`);
    }
  };

  return (
    <header className="topbar">
      <div className="topbar-left">
        <button
          type="button"
          className="mobile-menu-btn"
          onClick={onOpenSidebar}
          aria-label="Open navigation menu"
        >
          <Menu size={18} />
        </button>
        <span className="topbar-page-title">{pageTitle}</span>
        <StatusBadge
          label={apiHealthy === null ? 'Probing API' : apiHealthy ? 'API Live' : 'API Offline'}
          variant={apiHealthy === null ? 'neutral' : apiHealthy ? 'success' : 'danger'}
        />
      </div>

      <form className="topbar-search" onSubmit={handleQuickSearch} role="search">
        <Search size={15} color="var(--text-muted)" />
        <input
          type="search"
          value={quickQuery}
          onChange={(e) => setQuickQuery(e.target.value)}
          placeholder="Search mrc_..., ref_..., or reference"
          aria-label="Quick search"
        />
      </form>

      <div className="topbar-right">
        <div className="profile-pills">
          {isAdmin && (
            <span
              className="badge badge-neutral"
              title={adminUser ? `Authenticated as ${adminUser.email} (${adminUser.role})` : 'Admin Provisioning Session'}
            >
              <ShieldCheck size={13} />
              {adminUser ? `${adminUser.fullName} · ${adminUser.role}` : 'Admin'}
            </span>
          )}
          {isMerchant && merchantProfile && (
            <span className="badge badge-success" title={`Merchant: ${merchantProfile.merchantPublicId}`}>
              <UserCheck size={13} />
              {merchantProfile.name}
            </span>
          )}
        </div>
        {adminUser && (
          <>
            <Link to="/admin/mfa" className="btn btn-sm" title="Two-Factor Authentication">
              <ShieldCheck size={14} />
              <span>MFA</span>
            </Link>
            <Link to="/admin/change-password" className="btn btn-sm" title="Change Password">
              <KeyRound size={14} />
              <span>Password</span>
            </Link>
          </>
        )}
        <button
          type="button"
          className="btn btn-sm"
          onClick={async () => {
            await logout();
            navigate('/login');
          }}
          aria-label="Logout"
        >
          <LogOut size={14} />
          <span>Logout</span>
        </button>
      </div>
    </header>
  );
}

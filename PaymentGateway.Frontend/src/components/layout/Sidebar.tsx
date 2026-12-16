import { NavLink } from 'react-router-dom';
import {
  Activity,
  ArrowLeftRight,
  Building2,
  CreditCard,
  KeyRound,
  LayoutDashboard,
  RotateCcw,
  ScrollText,
  ShieldCheck,
  Webhook,
  type LucideIcon,
} from 'lucide-react';
import { useAuth } from '../../contexts/AuthContext';
import type { BackendRole } from '../../services/api/authService';

interface SidebarProps {
  isOpen: boolean;
  onClose: () => void;
}

interface NavItemConfig {
  to: string;
  label: string;
  icon: LucideIcon;
  end?: boolean;
  requiredRoles?: BackendRole[];
  requiredScopes?: string[];
  allowEither?: boolean;
}

const ADMIN_ROLES: BackendRole[] = ['SuperAdmin', 'Admin', 'Support', 'ReadOnly'];

const navItems: NavItemConfig[] = [
  { to: '/admin/dashboard', label: 'Dashboard', icon: LayoutDashboard, end: true },
  { to: '/admin/merchants', label: 'Merchants', icon: Building2, requiredRoles: ADMIN_ROLES },
  {
    to: '/admin/payments',
    label: 'Payments',
    icon: CreditCard,
    requiredRoles: ADMIN_ROLES,
    requiredScopes: ['payments:read'],
    allowEither: true,
  },
  {
    to: '/admin/transactions',
    label: 'Transactions',
    icon: ArrowLeftRight,
    requiredRoles: ADMIN_ROLES,
    requiredScopes: ['payments:read'],
    allowEither: true,
  },
  {
    to: '/admin/refunds',
    label: 'Refunds',
    icon: RotateCcw,
    requiredRoles: ADMIN_ROLES,
    requiredScopes: ['refunds:read'],
    allowEither: true,
  },
  {
    to: '/admin/webhooks',
    label: 'Webhooks',
    icon: Webhook,
    requiredRoles: ADMIN_ROLES,
    requiredScopes: ['webhooks:read'],
    allowEither: true,
  },
  {
    to: '/admin/api-credentials',
    label: 'API Credentials',
    icon: KeyRound,
    requiredRoles: ADMIN_ROLES,
    requiredScopes: ['payments:read'],
    allowEither: true,
  },
  { to: '/admin/logs', label: 'Logs & Monitoring', icon: ScrollText },
  { to: '/admin/mfa', label: 'Security & MFA', icon: ShieldCheck, requiredRoles: ADMIN_ROLES },
];

export function Sidebar({ isOpen, onClose }: SidebarProps) {
  const { hasRole, hasScope } = useAuth();

  const visibleItems = navItems.filter((item) => {
    const roleOk = !item.requiredRoles || item.requiredRoles.some((r) => hasRole(r));
    const scopeOk = !item.requiredScopes || item.requiredScopes.some((s) => hasScope(s));
    return item.allowEither ? roleOk || scopeOk : roleOk && scopeOk;
  });

  return (
    <>
      <div
        className={`sidebar-backdrop ${isOpen ? 'open' : ''}`}
        onClick={onClose}
        aria-hidden="true"
      />
      <aside className={`sidebar ${isOpen ? 'open' : ''}`} aria-label="Primary navigation">
        <div className="sidebar-brand">
          <div className="brand-mark">PG</div>
          <div className="brand-title">
            <span className="brand-name">PaymentGateway</span>
            <span className="brand-sub">Admin & Operations</span>
          </div>
        </div>

        <nav className="sidebar-nav">
          <div className="sidebar-section-label">Platform</div>
          {visibleItems.map((item) => {
            const Icon = item.icon;
            return (
              <NavLink
                key={item.to}
                to={item.to}
                end={item.end}
                onClick={onClose}
                className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}
              >
                <Icon size={18} />
                <span>{item.label}</span>
              </NavLink>
            );
          })}
        </nav>

        <div className="sidebar-footer">
          <div style={{ display: 'flex', alignItems: 'center', gap: '8px', color: '#e2e8f0' }}>
            <Activity size={14} />
            <span>Gateway Console</span>
          </div>
          <span>.NET 10 · Phase 7.2 Auth</span>
        </div>
      </aside>
    </>
  );
}

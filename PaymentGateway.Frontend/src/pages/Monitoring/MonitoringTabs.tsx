import { NavLink } from 'react-router-dom';
import { Activity, DatabaseZap, GitCompareArrows, ScrollText } from 'lucide-react';
import { useAuth } from '../../contexts/AuthContext';

export function MonitoringTabs() {
  const { isAdmin } = useAuth();
  if (!isAdmin) return null;

  const tabs = [
    { to: '/admin/logs', label: 'System & Workers', icon: Activity, end: true },
    { to: '/admin/logs/audit', label: 'Audit Logs', icon: ScrollText, end: false },
    { to: '/admin/logs/outbox', label: 'Outbox', icon: DatabaseZap, end: false },
    { to: '/admin/logs/reconciliation', label: 'Reconciliation', icon: GitCompareArrows, end: false },
  ];

  return (
    <div
      role="navigation"
      aria-label="Monitoring views"
      style={{
        display: 'flex',
        flexWrap: 'wrap',
        gap: '8px',
        marginBottom: '18px',
        paddingBottom: '12px',
        borderBottom: '1px solid var(--border-color)',
      }}
    >
      {tabs.map((tab) => {
        const Icon = tab.icon;
        return (
          <NavLink
            key={tab.to}
            to={tab.to}
            end={tab.end}
            className={({ isActive }) => `btn btn-sm ${isActive ? 'btn-primary' : ''}`}
          >
            <Icon size={14} />
            <span>{tab.label}</span>
          </NavLink>
        );
      })}
    </div>
  );
}

import type { ReactNode } from 'react';
import { Layers } from 'lucide-react';

interface EmptyStateProps {
  title: string;
  description: string;
  icon?: ReactNode;
  badgeText?: string;
}

export function EmptyState({
  title,
  description,
  icon,
  badgeText = 'Scheduled for Phase 2+',
}: EmptyStateProps) {
  return (
    <div className="empty-state">
      <div className="empty-icon">{icon ?? <Layers size={20} />}</div>
      <span className="badge badge-neutral">{badgeText}</span>
      <h3 style={{ margin: '6px 0 0', fontSize: '1.05rem' }}>{title}</h3>
      <p style={{ margin: 0, maxWidth: '520px', color: 'var(--text-secondary)', fontSize: '0.9rem' }}>
        {description}
      </p>
    </div>
  );
}

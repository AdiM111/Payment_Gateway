import { Card, EmptyState, StatusBadge } from '../common';
import type { ActivityFeedItem } from '../../utils/dashboardAnalytics';
import { formatUtcTimestamp } from '../../utils/formatters';

interface RecentActivitiesCardProps {
  activities: ActivityFeedItem[];
  phase?: string;
  environment?: string;
}

export function RecentActivitiesCard({
  activities,
  phase,
  environment,
}: RecentActivitiesCardProps) {
  return (
    <Card title="Recent Activities">
      {activities.length === 0 ? (
        <EmptyState
          title="No backend events in window"
          description={
            phase && environment
              ? `Gateway ${phase} (${environment}) is active. Central audit events require GET /api/v1/admin/audit-logs.`
              : 'No merchant creation, payment completion/failure, refund, or webhook failure events available.'
          }
          badgeText="Activity"
        />
      ) : (
        <ul className="activity-list" aria-label="Recent backend activities">
          {activities.map((item) => (
            <li key={item.id} className="activity-item">
              <div style={{ display: 'flex', justifyContent: 'space-between', gap: '10px', alignItems: 'center' }}>
                <strong style={{ fontSize: '0.88rem' }}>{item.title}</strong>
                <StatusBadge label={item.kind.replace('_', ' ')} variant={item.badgeVariant} />
              </div>
              <div style={{ fontSize: '0.83rem', color: 'var(--text-secondary)' }}>
                {item.detail}
              </div>
              <div className="text-muted">{formatUtcTimestamp(item.timestampUtc)}</div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

import { AlertTriangle, RefreshCw } from 'lucide-react';

interface ErrorBannerProps {
  title?: string;
  message: string;
  correlationId?: string | null;
  onRetry?: () => void;
}

export function ErrorBanner({
  title = 'Connection notice',
  message,
  correlationId,
  onRetry,
}: ErrorBannerProps) {
  return (
    <div className="error-banner" role="alert">
      <div style={{ display: 'flex', gap: '12px', alignItems: 'flex-start' }}>
        <AlertTriangle size={18} style={{ flexShrink: 0, marginTop: '2px' }} />
        <div>
          <strong style={{ display: 'block', marginBottom: '2px' }}>{title}</strong>
          <span style={{ fontSize: '0.88rem', display: 'block' }}>{message}</span>
          {correlationId && (
            <span
              className="mono"
              style={{ fontSize: '0.76rem', color: 'var(--text-muted)', marginTop: '4px', display: 'block' }}
            >
              Correlation ID: {correlationId}
            </span>
          )}
        </div>
      </div>
      {onRetry && (
        <button type="button" className="btn" onClick={onRetry}>
          <RefreshCw size={14} />
          Retry
        </button>
      )}
    </div>
  );
}

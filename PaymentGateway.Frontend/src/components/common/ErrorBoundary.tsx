import { Component, type ErrorInfo, type ReactNode } from 'react';
import { AlertTriangle, RefreshCw } from 'lucide-react';
import { errorMonitor, sanitizeClientMessage } from '../../utils/errorMonitor';

interface ErrorBoundaryProps {
  children: ReactNode;
}

interface ErrorBoundaryState {
  hasError: boolean;
  message: string;
  correlationId?: string;
}

export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  public state: ErrorBoundaryState = {
    hasError: false,
    message: '',
    correlationId: undefined,
  };

  public static getDerivedStateFromError(error: Error): ErrorBoundaryState {
    const maybeCorr = (error as unknown as { correlationId?: unknown }).correlationId;
    const correlationId = typeof maybeCorr === 'string' ? maybeCorr : undefined;

    return {
      hasError: true,
      message: sanitizeClientMessage(error.message || 'An unexpected rendering error occurred.'),
      correlationId,
    };
  }

  public componentDidCatch(error: Error, _errorInfo: ErrorInfo): void {
    // Capture strictly sanitized message without stack traces or internal state serialization.
    const maybeCorr = (error as unknown as { correlationId?: unknown }).correlationId;
    const correlationId = typeof maybeCorr === 'string' ? maybeCorr : undefined;
    errorMonitor.recordClientError('ui_boundary', error.message, correlationId);
  }

  public render() {
    if (this.state.hasError) {
      return (
        <div className="login-shell">
          <div className="login-card" role="alert">
            <div style={{ display: 'flex', alignItems: 'center', gap: '10px', color: 'var(--danger-text)', marginBottom: '8px' }}>
              <AlertTriangle size={20} />
              <h1 style={{ margin: 0, fontSize: '1.15rem' }}>Application View Error</h1>
            </div>
            <p style={{ margin: '0 0 10px', color: 'var(--text-secondary)', fontSize: '0.9rem' }}>
              {this.state.message}
            </p>
            {this.state.correlationId && (
              <p className="mono" style={{ margin: '0 0 14px', fontSize: '0.78rem', color: 'var(--text-muted)' }}>
                Support Correlation ID: {this.state.correlationId}
              </p>
            )}
            <button
              type="button"
              className="btn btn-primary"
              onClick={() => this.setState({ hasError: false, message: '', correlationId: undefined })}
            >
              <RefreshCw size={14} />
              <span>Recover View</span>
            </button>
          </div>
        </div>
      );
    }

    return this.props.children;
  }
}

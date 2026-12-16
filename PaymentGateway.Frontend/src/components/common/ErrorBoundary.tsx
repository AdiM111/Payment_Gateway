import { Component, type ErrorInfo, type ReactNode } from 'react';
import { AlertTriangle, RefreshCw } from 'lucide-react';

interface ErrorBoundaryProps {
  children: ReactNode;
}

interface ErrorBoundaryState {
  hasError: boolean;
  message: string;
}

export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  public state: ErrorBoundaryState = {
    hasError: false,
    message: '',
  };

  public static getDerivedStateFromError(error: Error): ErrorBoundaryState {
    return {
      hasError: true,
      message: error.message || 'An unexpected rendering error occurred.',
    };
  }

  public componentDidCatch(_error: Error, _errorInfo: ErrorInfo): void {
    // Deliberately suppress raw stack or state serialization to browser console.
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
            <p style={{ margin: '0 0 14px', color: 'var(--text-secondary)', fontSize: '0.9rem' }}>
              {this.state.message}
            </p>
            <button
              type="button"
              className="btn btn-primary"
              onClick={() => this.setState({ hasError: false, message: '' })}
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

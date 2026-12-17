export interface ClientErrorRecord {
  id: string;
  timestampUtc: string;
  source: 'api' | 'ui_boundary' | 'unhandled_rejection' | 'runtime_error';
  message: string;
  correlationId?: string;
  status?: number;
  endpoint?: string;
}

const MAX_CLIENT_ERRORS = 40;
const recordedErrors: ClientErrorRecord[] = [];
const listeners = new Set<() => void>();
let handlersInstalled = false;

export function sanitizeClientMessage(raw: string | null | undefined): string {
  if (!raw) return 'An unexpected error occurred.';
  return String(raw)
    .split(/[\r\n]+/)[0]
    .replace(/\bBearer\s+[A-Za-z0-9._\-+/=]+/gi, 'Bearer [REDACTED]')
    .replace(/\b(pg_(?:live|test)_[A-Za-z0-9]+)\.[A-Za-z0-9_\-]+/g, '$1.[REDACTED]')
    .replace(/\b(rzp_(?:live|test)_)[A-Za-z0-9]+/g, '$1[REDACTED]')
    .replace(/\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{6,}\b/g, '[REDACTED_JWT]')
    .slice(0, 300);
}

function stripQueryString(url: string | undefined): string | undefined {
  if (!url) return undefined;
  const idx = url.indexOf('?');
  return idx >= 0 ? url.slice(0, idx) : url;
}

function pushRecord(record: ClientErrorRecord): void {
  recordedErrors.unshift(record);
  if (recordedErrors.length > MAX_CLIENT_ERRORS) {
    recordedErrors.length = MAX_CLIENT_ERRORS;
  }
  listeners.forEach((cb) => {
    try {
      cb();
    } catch {
      // Listener errors must never propagate
    }
  });
}

export const errorMonitor = {
  recordApiError(params: {
    message: string;
    status?: number;
    correlationId?: string;
    url?: string;
  }): void {
    pushRecord({
      id: `err_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`,
      timestampUtc: new Date().toISOString(),
      source: 'api',
      message: sanitizeClientMessage(params.message),
      status: params.status,
      correlationId: params.correlationId,
      endpoint: stripQueryString(params.url),
    });
  },

  recordClientError(
    source: 'ui_boundary' | 'unhandled_rejection' | 'runtime_error',
    message: string,
    correlationId?: string,
  ): void {
    pushRecord({
      id: `err_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`,
      timestampUtc: new Date().toISOString(),
      source,
      message: sanitizeClientMessage(message),
      correlationId,
    });
  },

  getRecordedErrors(): ClientErrorRecord[] {
    return [...recordedErrors];
  },

  clear(): void {
    recordedErrors.length = 0;
    listeners.forEach((cb) => {
      try {
        cb();
      } catch {
        // Ignore
      }
    });
  },

  subscribe(listener: () => void): () => void {
    listeners.add(listener);
    return () => {
      listeners.delete(listener);
    };
  },
};

export function installGlobalErrorHandlers(): void {
  if (handlersInstalled || typeof window === 'undefined') {
    return;
  }

  handlersInstalled = true;

  window.addEventListener('unhandledrejection', (event: PromiseRejectionEvent) => {
    const reason = event.reason;
    if (reason && typeof reason === 'object' && (reason as { name?: string }).name === 'CanceledError') {
      return;
    }

    const message =
      reason instanceof Error
        ? reason.message
        : typeof reason === 'string'
          ? reason
          : 'Unhandled asynchronous operation failure.';
    const correlationId =
      reason && typeof reason === 'object'
        ? (reason as { correlationId?: string }).correlationId
        : undefined;

    errorMonitor.recordClientError('unhandled_rejection', message, correlationId);
  });

  window.addEventListener('error', (event: ErrorEvent) => {
    const message = event.message || event.error?.message || 'Unexpected runtime script error.';
    errorMonitor.recordClientError('runtime_error', message);
  });
}

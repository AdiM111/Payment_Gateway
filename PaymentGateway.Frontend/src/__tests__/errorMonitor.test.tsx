import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { ErrorBanner, ErrorBoundary } from '../components/common';
import { AuthProvider } from '../contexts/AuthContext';
import { SystemMonitoringPage } from '../pages/Monitoring/SystemMonitoringPage';
import { ApiError } from '../services/api/apiErrorHandler';
import { authService } from '../services/api/authService';
import { monitoringService } from '../services/monitoringService';
import { systemService } from '../services/systemService';
import { errorMonitor, installGlobalErrorHandlers, sanitizeClientMessage } from '../utils/errorMonitor';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

function BrokenChild({ crashWith }: { crashWith: Error }): never {
  throw crashWith;
}

describe('Phase 7.20 Frontend Error Monitoring & Observability UI', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    errorMonitor.clear();
    document.cookie = 'pg_csrf_token=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 0.9,
      checks: [{ name: 'self', status: 'Healthy', durationMs: 0.5, description: 'OK' }],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 4.1,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 3.0, description: 'Ready' }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 7.20',
      environment: 'Development',
      version: '1.0.0',
      runtime: '.NET 10.0',
      utcNow: '2026-12-16T08:00:00Z',
      correlationId: 'corr-info-1',
    });
  });

  afterEach(() => {
    errorMonitor.clear();
  });

  it('sanitizes secrets in client errors, captures ErrorBoundary crashes with correlation IDs, and renders ErrorBanner cleanly', () => {
    const scrubbed = sanitizeClientMessage('Auth failed Bearer super.secret.token pg_test_abc123.secretvalue');
    expect(scrubbed).not.toContain('super.secret.token');
    expect(scrubbed).not.toContain('secretvalue');
    expect(scrubbed).toContain('[REDACTED]');

    const apiErr = Object.assign(new Error('Downstream payment timeout Bearer top.secret.jwt'), {
      correlationId: 'corr_ui_999',
    });

    const spyConsole = vi.spyOn(console, 'error').mockImplementation(() => {});
    render(
      <ErrorBoundary>
        <BrokenChild crashWith={apiErr} />
      </ErrorBoundary>,
    );
    spyConsole.mockRestore();

    expect(screen.getByRole('alert')).toBeInTheDocument();
    expect(screen.getByText(/Support Correlation ID: corr_ui_999/i)).toBeInTheDocument();
    expect(screen.queryByText(/top\.secret\.jwt/)).not.toBeInTheDocument();

    const recorded = errorMonitor.getRecordedErrors();
    expect(recorded.some((e) => e.source === 'ui_boundary' && e.correlationId === 'corr_ui_999')).toBe(true);

    render(
      <ErrorBanner
        title="Gateway notice"
        message="Unable to complete request."
        correlationId="corr_banner_123"
      />,
    );
    expect(screen.getByText(/Correlation ID: corr_banner_123/i)).toBeInTheDocument();
  });

  it('captures unhandledrejection events globally without throwing', () => {
    installGlobalErrorHandlers();
    act(() => {
      const event = new Event('unhandledrejection') as PromiseRejectionEvent;
      Object.defineProperty(event, 'reason', {
        value: new ApiError('Server error occurred', 500, 'internal_error', 'corr_prom_77'),
      });
      window.dispatchEvent(event);
    });

    const entries = errorMonitor.getRecordedErrors();
    expect(entries.some((e) => e.source === 'unhandled_rejection' && e.correlationId === 'corr_prom_77')).toBe(true);
  });

  it('renders Admin API metrics, endpoint latency, worker cycle durations, and filters/paginates server application logs', async () => {
    document.cookie = 'pg_csrf_token=csrf-obs; path=/';
    vi.spyOn(authService, 'checkSessionRestorationSupported').mockResolvedValue({
      restoredAdminJwt: {
        accessToken: 'jwt-obs',
        expiresAtUtc: '2026-12-16T12:00:00Z',
        csrfToken: 'csrf-obs',
        requiresMfa: false,
        mfaEnrollmentRequired: false,
        mfaChallengeToken: null,
        challengeExpiresAtUtc: null,
        user: {
          id: 'usr_obs_1',
          fullName: 'Obs Admin',
          email: 'admin@paymentgateway.local',
          role: 'SuperAdmin',
          isActive: true,
          mustChangePassword: false,
          mfaEnabled: true,
          mfaRequired: false,
          permissions: ['monitoring:read'],
          lastLoginAtUtc: '2026-12-16T08:00:00Z',
        },
      },
      restoredMerchant: undefined,
    });

    vi.spyOn(monitoringService, 'getWorkersHealth').mockResolvedValue({
      checkedAtUtc: '2026-12-16T08:00:00Z',
      workers: [
        {
          workerName: 'OutboxWorker',
          currentStatus: 'Healthy',
          isHeartbeatLive: true,
          statusNote: 'Active',
          pollIntervalSeconds: 5,
          lastExecutionAtUtc: '2026-12-16T08:00:00Z',
          lastSucceededAtUtc: '2026-12-16T08:00:00Z',
          lastFailedAtUtc: null,
          lastErrorSummary: null,
          lastBatchProcessedCount: 4,
          pendingWorkload: 1,
          failedWorkload: 0,
          processedCount: 240,
          oldestPendingAtUtc: null,
          successfulCycles: 50,
          failedCycles: 1,
          lastCycleDurationMs: 18,
          avgCycleDurationMs: 14.5,
        },
      ],
    });

    vi.spyOn(monitoringService, 'getObservabilitySummary').mockResolvedValue({
      generatedAtUtc: '2026-12-16T08:00:00Z',
      health: {
        overallStatus: 'Healthy',
        checkedAtUtc: '2026-12-16T08:00:00Z',
        application: 'PaymentGateway.API',
        environment: 'Development',
        dependencies: [
          { name: 'api-liveness', status: 'Healthy', durationMs: 0.1, description: 'Responsive' },
          { name: 'sqlserver', status: 'Healthy', durationMs: 2.3, description: 'SQL Server connection established cleanly.' },
          { name: 'payment-provider', status: 'Healthy', durationMs: 0, description: 'MockProvider active.' },
        ],
      },
      apiPerformance: {
        collectedSinceUtc: '2026-12-16T07:00:00Z',
        slowRequestThresholdMs: 500,
        totalRequests: 420,
        errorCount: 3,
        slowRequestCount: 2,
        avgDurationMs: 19.4,
        p95DurationMs: 65.2,
        maxDurationMs: 610.0,
        statusDistribution: { status2xx: 400, status3xx: 0, status4xx: 17, status5xx: 3 },
        endpoints: [
          {
            method: 'POST',
            routeTemplate: 'api/v{version:apiVersion}/payments',
            requestCount: 150,
            errorCount: 1,
            slowRequestCount: 1,
            avgDurationMs: 32.5,
            p95DurationMs: 90.0,
            maxDurationMs: 610.0,
          },
        ],
      },
      databaseDiagnostics: {
        totalQueriesRecorded: 980,
        slowQueriesCount: 1,
        failedQueriesCount: 0,
        avgQueryDurationMs: 4.2,
        maxQueryDurationMs: 280.1,
      },
      outbox: { pending: 1, processing: 0, processed: 240, failed: 0, totalRetries: 2, oldestPendingAtUtc: null },
      webhookDeliveries: { pending: 0, retrying: 1, succeeded: 112, failedOrDeadLettered: 2, totalRetries: 5 },
      providerWebhooks: { totalReceived: 80, processed: 78, duplicate: 1, invalidSignature: 1, failed: 0 },
      workers: [],
      recentErrorCount: 2,
      recentWarningCount: 4,
    });

    const listLogsSpy = vi
      .spyOn(monitoringService, 'listApplicationLogs')
      .mockResolvedValueOnce({
        items: [
          {
            id: 'log_1',
            timestampUtc: '2026-12-16T08:00:00Z',
            level: 'Error',
            application: 'PaymentGateway.API',
            environment: 'Development',
            correlationId: 'corr-err-555',
            category: 'GlobalExceptionMiddleware',
            message: 'Downstream timeout recorded safely',
            exceptionSummary: 'TimeoutException: Operation timed out',
          },
        ],
        pageSize: 15,
        nextCursor: 'page2_cursor',
        hasMore: true,
      })
      .mockResolvedValueOnce({
        items: [
          {
            id: 'log_2',
            timestampUtc: '2026-12-16T07:55:00Z',
            level: 'Warning',
            application: 'PaymentGateway.Worker',
            environment: 'Development',
            correlationId: 'corr-err-555',
            category: 'OutboxWorker',
            message: 'Webhook retry scheduled for transient HTTP 503',
            exceptionSummary: null,
          },
        ],
        pageSize: 15,
        nextCursor: null,
        hasMore: false,
      });

    render(
      <MemoryRouter>
        <AuthProvider>
          <SystemMonitoringPage />
        </AuthProvider>
      </MemoryRouter>,
    );

    expect(await screen.findByText('420 requests')).toBeInTheDocument();
    expect(screen.getByText('19.4 ms avg')).toBeInTheDocument();
    expect(screen.getByText('2 Errors · 4 Warnings')).toBeInTheDocument();
    expect(screen.getByText(/api\/v\{version:apiVersion\}\/payments/)).toBeInTheDocument();
    expect(screen.getByText(/Cycles OK\/Fail: 50\/1/)).toBeInTheDocument();
    expect(screen.getByText('Downstream timeout recorded safely')).toBeInTheDocument();

    const user = userEvent.setup();
    await user.selectOptions(screen.getByLabelText('Log severity filter'), 'Warning');
    await user.type(screen.getByLabelText('Correlation ID search'), 'corr-err-555');
    await user.click(screen.getByRole('button', { name: 'Filter Logs' }));

    expect(await screen.findByText(/Webhook retry scheduled for transient HTTP 503/i)).toBeInTheDocument();
    expect(listLogsSpy).toHaveBeenLastCalledWith(
      expect.objectContaining({
        level: 'Warning',
        correlationId: 'corr-err-555',
      }),
      expect.anything(),
    );
    expect(listLogsSpy).toHaveBeenCalledTimes(2);
  });
});

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../App';
import { apiClient } from '../services/apiClient';
import { monitoringService } from '../services/monitoringService';
import { systemService } from '../services/systemService';

vi.mock('../services/systemService', () => ({
  systemService: {
    getLiveness: vi.fn(),
    getReadiness: vi.fn(),
    getSystemInfo: vi.fn(),
  },
}));

async function loginAsAdminToMonitoring() {
  const user = userEvent.setup();
  vi.spyOn(apiClient, 'get').mockResolvedValue({
    data: { items: [], pageSize: 1, nextCursor: null, hasMore: false },
  });

  render(<App />);
  await user.click(screen.getByRole('tab', { name: /Provisioning Key/i }));
  await user.type(screen.getByLabelText(/Admin Provisioning Key/i), 'admin-test-key');
  await user.click(screen.getByRole('button', { name: /Sign In/i }));
  await screen.findByRole('heading', { name: 'Platform Dashboard' });
  await user.click(screen.getByRole('link', { name: 'Logs & Monitoring' }));
  return user;
}

describe('Phase 7.9 Audit Logs & System Monitoring', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    window.localStorage.clear();
    window.sessionStorage.clear();
    window.history.pushState({}, '', '/');

    vi.mocked(systemService.getLiveness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 1.0,
      checks: [{ name: 'self', status: 'Healthy', durationMs: 0.4, description: 'Process running.' }],
    });
    vi.mocked(systemService.getReadiness).mockResolvedValue({
      status: 'Healthy',
      totalDurationMs: 4.5,
      checks: [{ name: 'sqlserver', status: 'Healthy', durationMs: 3.1, description: 'SQL ready' }],
    });
    vi.mocked(systemService.getSystemInfo).mockResolvedValue({
      service: 'PaymentGateway.API',
      phase: 'Phase 7.9 - Observability & Operations',
      environment: 'Development',
      version: '1.0.0.0',
      runtime: '.NET 10.0',
      utcNow: '2026-12-14T10:30:00Z',
      correlationId: 'corr-79',
    });
  });

  it('displays API health, environment/version/runtime, and real worker health including Unavailable states', async () => {
    vi.spyOn(monitoringService, 'getWorkersHealth')
      .mockRejectedValueOnce(new Error('Workers health probe timed out'))
      .mockResolvedValueOnce({
        checkedAtUtc: '2026-12-14T10:30:00Z',
        workers: [
          {
            workerName: 'OutboxWorker',
            currentStatus: 'Unavailable',
            isHeartbeatLive: false,
            statusNote: 'No live worker execution heartbeat recorded.',
            pollIntervalSeconds: null,
            lastExecutionAtUtc: null,
            lastSucceededAtUtc: null,
            lastFailedAtUtc: null,
            lastErrorSummary: null,
            lastBatchProcessedCount: null,
            pendingWorkload: 3,
            failedWorkload: 0,
            processedCount: 14,
            oldestPendingAtUtc: '2026-12-14T10:20:00Z',
          },
          {
            workerName: 'WebhookDeliveryWorker',
            currentStatus: 'Healthy',
            isHeartbeatLive: true,
            statusNote: 'Worker heartbeat active within configured polling interval.',
            pollIntervalSeconds: 5,
            lastExecutionAtUtc: '2026-12-14T10:29:58Z',
            lastSucceededAtUtc: '2026-12-14T10:29:58Z',
            lastFailedAtUtc: null,
            lastErrorSummary: null,
            lastBatchProcessedCount: 2,
            pendingWorkload: 0,
            failedWorkload: 1,
            processedCount: 42,
            oldestPendingAtUtc: null,
          },
          {
            workerName: 'ReconciliationWorker',
            currentStatus: 'Degraded',
            isHeartbeatLive: true,
            statusNote: 'Last cycle failed (1 consecutive failures).',
            pollIntervalSeconds: 30,
            lastExecutionAtUtc: '2026-12-14T10:29:45Z',
            lastSucceededAtUtc: '2026-12-14T10:28:45Z',
            lastFailedAtUtc: '2026-12-14T10:29:45Z',
            lastErrorSummary: 'TimeoutException: Provider poll failed Password=[REDACTED]',
            lastBatchProcessedCount: 0,
            pendingWorkload: 2,
            failedWorkload: 1,
            processedCount: 8,
            oldestPendingAtUtc: '2026-12-14T10:15:00Z',
          },
        ],
      });

    const user = await loginAsAdminToMonitoring();

    expect(await screen.findByText('Workers health probe timed out')).toBeInTheDocument();
    expect(screen.getByText('sqlserver')).toBeInTheDocument();
    expect(screen.getByText(/Development · v1\.0\.0\.0 · \.NET 10\.0/i)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('OutboxWorker')).toBeInTheDocument();
    expect(screen.getByText('WebhookDeliveryWorker')).toBeInTheDocument();
    expect(screen.getByText('ReconciliationWorker')).toBeInTheDocument();
    expect(screen.getByText('TimeoutException: Provider poll failed Password=[REDACTED]')).toBeInTheDocument();
  });

  it('supports Audit Logs, Outbox Monitoring, and Reconciliation views with filters, pagination, and diagnostics modals', async () => {
    vi.spyOn(monitoringService, 'getWorkersHealth').mockResolvedValue({
      checkedAtUtc: '2026-12-14T10:30:00Z',
      workers: [],
    });

    const listAuditSpy = vi
      .spyOn(monitoringService, 'listAuditLogs')
      .mockResolvedValueOnce({
        items: [
          {
            id: '11111111-1111-1111-1111-111111111111',
            merchantPublicId: 'mrc_alpha',
            merchantName: 'Alpha Commerce',
            actor: 'admin:dev',
            actorType: 'Admin',
            action: 'credential.created',
            resourceType: 'ApiCredential',
            resourceId: 'key_01',
            outcome: 'success',
            correlationId: 'corr-1',
            timestampUtc: '2026-12-14T10:00:00Z',
          },
        ],
        pageSize: 25,
        nextCursor: 'audit_p2',
        hasMore: true,
      })
      .mockResolvedValue({
        items: [],
        pageSize: 25,
        nextCursor: null,
        hasMore: false,
      });

    vi.spyOn(monitoringService, 'getAuditLogDetails').mockResolvedValue({
      id: '11111111-1111-1111-1111-111111111111',
      merchantPublicId: 'mrc_alpha',
      merchantName: 'Alpha Commerce',
      actor: 'admin:dev',
      actorType: 'Admin',
      action: 'credential.created',
      resourceType: 'ApiCredential',
      resourceId: 'key_01',
      outcome: 'success',
      correlationId: 'corr-1',
      timestampUtc: '2026-12-14T10:00:00Z',
      detailsSummary: 'KeyPrefix=pg_test_123;Environment=Test;secret=[REDACTED]',
    });

    const listOutboxSpy = vi.spyOn(monitoringService, 'listOutboxMessages').mockResolvedValue({
      items: [
        {
          id: '22222222-2222-2222-2222-222222222222',
          aggregateType: 'Payment',
          aggregateId: '33333333-3333-3333-3333-333333333333',
          eventType: 'payment.captured',
          status: 'Failed',
          retryCount: 2,
          createdAtUtc: '2026-12-14T10:05:00Z',
          processedAtUtc: '2026-12-14T10:05:30Z',
          nextAttemptAtUtc: '2026-12-14T10:06:00Z',
          lockedUntilUtc: null,
          correlationId: 'corr-2',
          errorSummary: 'Transient error',
        },
      ],
      pageSize: 25,
      nextCursor: null,
      hasMore: false,
    });

    vi.spyOn(monitoringService, 'getOutboxMessageDetails').mockResolvedValue({
      id: '22222222-2222-2222-2222-222222222222',
      aggregateType: 'Payment',
      aggregateId: '33333333-3333-3333-3333-333333333333',
      eventType: 'payment.captured',
      status: 'Failed',
      retryCount: 2,
      createdAtUtc: '2026-12-14T10:05:00Z',
      processedAtUtc: '2026-12-14T10:05:30Z',
      nextAttemptAtUtc: '2026-12-14T10:06:00Z',
      lockedUntilUtc: null,
      correlationId: 'corr-2',
      errorSummary: 'Transient error',
      sanitizedPayloadSummary: '{"paymentPublicId":"pay_123","currency":"USD"}',
      deliveries: [],
    });

    const listRecSpy = vi.spyOn(monitoringService, 'listReconciliations').mockResolvedValue({
      items: [
        {
          reconciliationId: 'pay_timeout_01',
          recordType: 'Payment',
          provider: 'mock',
          merchantPublicId: 'mrc_alpha',
          merchantName: 'Alpha Commerce',
          paymentReference: 'pay_timeout_01',
          providerReference: 'mock_ref_9',
          internalStatus: 'Processing',
          providerStatus: 'timeout_unknown',
          reconciliationResult: 'Mismatch',
          hasMismatch: true,
          differenceSummary: 'Payment remains Processing while attempt ended Unknown.',
          createdAtUtc: '2026-12-14T10:10:00Z',
          lastEvaluatedAtUtc: '2026-12-14T10:12:00Z',
        },
      ],
      pageSize: 25,
      nextCursor: null,
      hasMore: false,
    });

    vi.spyOn(monitoringService, 'getReconciliationDetails').mockResolvedValue({
      reconciliationId: 'pay_timeout_01',
      recordType: 'Payment',
      provider: 'mock',
      merchantPublicId: 'mrc_alpha',
      merchantName: 'Alpha Commerce',
      paymentReference: 'pay_timeout_01',
      providerReference: 'mock_ref_9',
      internalStatus: 'Processing',
      providerStatus: 'timeout_unknown',
      reconciliationResult: 'Mismatch',
      hasMismatch: true,
      differenceSummary: 'Payment remains Processing while attempt ended Unknown.',
      createdAtUtc: '2026-12-14T10:10:00Z',
      lastEvaluatedAtUtc: '2026-12-14T10:12:00Z',
      amountMinorUnits: 2500,
      currency: 'USD',
      recentAttempts: [
        {
          attemptNumber: 1,
          operation: 'Create',
          status: 'Unknown',
          provider: 'mock',
          providerReference: null,
          failureCode: 'provider_timeout',
          failureMessage: 'Timed out',
          startedAtUtc: '2026-12-14T10:10:00Z',
          completedAtUtc: '2026-12-14T10:10:05Z',
        },
      ],
      auditHistory: [],
    });

    const user = await loginAsAdminToMonitoring();

    // Audit Logs
    await user.click(screen.getByRole('link', { name: 'Audit Logs' }));
    expect(await screen.findByText('credential.created')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Inspect' }));
    const auditModal = await screen.findByRole('dialog');
    expect(within(auditModal).getByText(/secret=\[REDACTED\]/)).toBeInTheDocument();
    await user.click(within(auditModal).getByRole('button', { name: 'Close modal' }));

    await user.selectOptions(screen.getByLabelText('Actor Type'), 'Admin');
    await waitFor(() => {
      expect(listAuditSpy).toHaveBeenLastCalledWith(
        expect.objectContaining({ actorType: 'Admin' }),
        expect.any(AbortSignal),
      );
    });
    expect(await screen.findByText('No audit logs matched')).toBeInTheDocument();

    // Outbox Monitoring
    await user.click(screen.getByRole('link', { name: 'Outbox' }));
    expect(await screen.findByText('payment.captured')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Details' }));
    const outboxModal = await screen.findByRole('dialog');
    expect(within(outboxModal).getByText(/pay_123/)).toBeInTheDocument();
    await user.click(within(outboxModal).getByRole('button', { name: 'Close modal' }));

    await user.selectOptions(screen.getByLabelText('Processing Status'), 'Failed');
    await waitFor(() => {
      expect(listOutboxSpy).toHaveBeenLastCalledWith(
        expect.objectContaining({ status: 'Failed' }),
        expect.any(AbortSignal),
      );
    });

    // Reconciliation Monitoring
    await user.click(screen.getByRole('link', { name: 'Reconciliation' }));
    expect(await screen.findByText('Payment remains Processing while attempt ended Unknown.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Diagnostics' }));
    const recModal = await screen.findByRole('dialog');
    expect(within(recModal).getByText(/provider_timeout/)).toBeInTheDocument();
    await user.click(within(recModal).getByRole('button', { name: 'Close modal' }));

    await user.selectOptions(screen.getByLabelText('Result'), 'Mismatch');
    await waitFor(() => {
      expect(listRecSpy).toHaveBeenLastCalledWith(
        expect.objectContaining({ result: 'Mismatch' }),
        expect.any(AbortSignal),
      );
    });
  });
});

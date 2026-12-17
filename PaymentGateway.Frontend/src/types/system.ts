export interface HealthCheckEntry {
  name: string;
  status: 'Healthy' | 'Degraded' | 'Unhealthy' | string;
  description?: string | null;
  durationMs: number;
}

export interface HealthReport {
  status: 'Healthy' | 'Degraded' | 'Unhealthy' | string;
  totalDurationMs: number;
  correlationId?: string;
  checks: HealthCheckEntry[];
}

export interface SystemInfo {
  service: string;
  phase: string;
  environment: string;
  version?: string;
  runtime?: string;
  utcNow: string;
  correlationId: string;
}

export interface AdminAuditLogSummaryDto {
  id: string;
  merchantPublicId: string | null;
  merchantName: string | null;
  actor: string;
  actorType: 'Admin' | 'Merchant' | 'Worker' | 'ProviderWebhook' | 'System' | string;
  action: string;
  resourceType: string;
  resourceId: string;
  outcome: string;
  correlationId: string | null;
  timestampUtc: string;
}

export interface AdminAuditLogDetailsDto extends AdminAuditLogSummaryDto {
  detailsSummary: string | null;
}

export interface AdminListAuditLogsParams {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  actorType?: string;
  action?: string;
  resourceType?: string;
  outcome?: string;
  merchantId?: string;
  fromUtc?: string;
  toUtc?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminOutboxSummaryDto {
  id: string;
  aggregateType: string;
  aggregateId: string;
  eventType: string;
  status: 'Pending' | 'Processing' | 'Processed' | 'Failed' | string;
  retryCount: number;
  createdAtUtc: string;
  processedAtUtc: string | null;
  nextAttemptAtUtc: string | null;
  lockedUntilUtc: string | null;
  correlationId: string | null;
  errorSummary: string | null;
}

export interface AdminOutboxDeliveryLinkDto {
  deliveryId: string;
  endpointPublicId: string;
  eventType: string;
  status: string;
  attemptCount: number;
  lastResponseStatusCode: number | null;
  nextAttemptAtUtc: string | null;
}

export interface AdminOutboxDetailsDto extends AdminOutboxSummaryDto {
  sanitizedPayloadSummary: string | null;
  deliveries: AdminOutboxDeliveryLinkDto[];
}

export interface AdminListOutboxParams {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  status?: string;
  eventType?: string;
  fromUtc?: string;
  toUtc?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminReconciliationSummaryDto {
  reconciliationId: string;
  recordType: 'Payment' | 'Refund' | 'ProviderEvent' | string;
  provider: string;
  merchantPublicId: string | null;
  merchantName: string | null;
  paymentReference: string | null;
  providerReference: string | null;
  internalStatus: string;
  providerStatus: string | null;
  reconciliationResult: 'Pending' | 'Mismatch' | 'Reconciled' | 'Failed' | string;
  hasMismatch: boolean;
  differenceSummary: string | null;
  createdAtUtc: string;
  lastEvaluatedAtUtc: string | null;
}

export interface AdminReconciliationAttemptDto {
  attemptNumber: number;
  operation: string;
  status: string;
  provider: string;
  providerReference: string | null;
  failureCode: string | null;
  failureMessage: string | null;
  startedAtUtc: string;
  completedAtUtc: string | null;
}

export interface AdminReconciliationDetailsDto extends AdminReconciliationSummaryDto {
  amountMinorUnits: number | null;
  currency: string | null;
  recentAttempts: AdminReconciliationAttemptDto[];
  auditHistory: AdminAuditLogSummaryDto[];
}

export interface AdminListReconciliationParams {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  provider?: string;
  result?: string;
  merchantId?: string;
  fromUtc?: string;
  toUtc?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminWorkerHealthDto {
  workerName: string;
  currentStatus: 'Healthy' | 'Degraded' | 'Unhealthy' | 'Stale' | 'Unavailable' | string;
  isHeartbeatLive: boolean;
  statusNote: string;
  pollIntervalSeconds: number | null;
  lastExecutionAtUtc: string | null;
  lastSucceededAtUtc: string | null;
  lastFailedAtUtc: string | null;
  lastErrorSummary: string | null;
  lastBatchProcessedCount: number | null;
  pendingWorkload: number;
  failedWorkload: number;
  processedCount: number;
  oldestPendingAtUtc: string | null;
  successfulCycles?: number;
  failedCycles?: number;
  lastCycleDurationMs?: number | null;
  avgCycleDurationMs?: number | null;
}

export interface AdminWorkersHealthResponseDto {
  checkedAtUtc: string;
  workers: AdminWorkerHealthDto[];
}

export interface AdminListApplicationLogsParams {
  pageSize?: number;
  cursor?: string | null;
  level?: string;
  search?: string;
  correlationId?: string;
  fromUtc?: string;
  toUtc?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminApplicationLogEntryDto {
  id: string;
  timestampUtc: string;
  level: string;
  application: string;
  environment: string;
  correlationId: string | null;
  category: string;
  message: string;
  exceptionSummary: string | null;
}

export interface AdminStatusDistributionDto {
  status2xx: number;
  status3xx: number;
  status4xx: number;
  status5xx: number;
}

export interface AdminEndpointPerformanceDto {
  method: string;
  routeTemplate: string;
  requestCount: number;
  errorCount: number;
  slowRequestCount: number;
  avgDurationMs: number;
  p95DurationMs: number;
  maxDurationMs: number;
}

export interface AdminApiPerformanceDto {
  collectedSinceUtc: string;
  slowRequestThresholdMs: number;
  totalRequests: number;
  errorCount: number;
  slowRequestCount: number;
  avgDurationMs: number;
  p95DurationMs: number;
  maxDurationMs: number;
  statusDistribution: AdminStatusDistributionDto;
  endpoints: AdminEndpointPerformanceDto[];
}

export interface AdminDependencyHealthItemDto {
  name: string;
  status: string;
  durationMs: number;
  description: string;
}

export interface AdminDetailedHealthDto {
  overallStatus: string;
  checkedAtUtc: string;
  application: string;
  environment: string;
  dependencies: AdminDependencyHealthItemDto[];
}

export interface AdminWebhookDeliveryStatusSummaryDto {
  pending: number;
  retrying: number;
  succeeded: number;
  failedOrDeadLettered: number;
  totalRetries: number;
}

export interface AdminProviderWebhookSummaryDto {
  totalReceived: number;
  processed: number;
  duplicate: number;
  invalidSignature: number;
  failed: number;
}

export interface AdminOutboxStatusSummaryDto {
  pending: number;
  processing: number;
  processed: number;
  failed: number;
  totalRetries: number;
  oldestPendingAtUtc: string | null;
}

export interface AdminDatabaseDiagnosticsDto {
  totalQueriesRecorded: number;
  slowQueriesCount: number;
  failedQueriesCount: number;
  avgQueryDurationMs: number;
  maxQueryDurationMs: number;
}

export interface AdminObservabilitySummaryDto {
  generatedAtUtc: string;
  health: AdminDetailedHealthDto;
  apiPerformance: AdminApiPerformanceDto;
  databaseDiagnostics: AdminDatabaseDiagnosticsDto;
  outbox: AdminOutboxStatusSummaryDto;
  webhookDeliveries: AdminWebhookDeliveryStatusSummaryDto;
  providerWebhooks: AdminProviderWebhookSummaryDto;
  workers: AdminWorkerHealthDto[];
  recentErrorCount: number;
  recentWarningCount: number;
}

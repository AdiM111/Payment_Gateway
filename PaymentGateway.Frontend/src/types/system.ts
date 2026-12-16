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
}

export interface AdminWorkersHealthResponseDto {
  checkedAtUtc: string;
  workers: AdminWorkerHealthDto[];
}

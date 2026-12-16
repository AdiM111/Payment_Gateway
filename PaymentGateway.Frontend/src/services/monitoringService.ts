import { apiClient } from './apiClient';
import type { PagedResult } from '../types/gateway';
import type {
  AdminAuditLogDetailsDto,
  AdminAuditLogSummaryDto,
  AdminListAuditLogsParams,
  AdminListOutboxParams,
  AdminListReconciliationParams,
  AdminOutboxDetailsDto,
  AdminOutboxSummaryDto,
  AdminReconciliationDetailsDto,
  AdminReconciliationSummaryDto,
  AdminWorkersHealthResponseDto,
} from '../types/system';

export const monitoringService = {
  async listAuditLogs(
    params: AdminListAuditLogsParams = {},
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminAuditLogSummaryDto>> {
    const queryParams: Record<string, string | number> = {
      pageSize: params.pageSize ?? 25,
    };
    if (params.cursor) queryParams.cursor = params.cursor;
    if (params.search?.trim()) queryParams.search = params.search.trim();
    if (params.actorType) queryParams.actorType = params.actorType;
    if (params.action?.trim()) queryParams.action = params.action.trim();
    if (params.resourceType?.trim()) queryParams.resourceType = params.resourceType.trim();
    if (params.outcome) queryParams.outcome = params.outcome;
    if (params.merchantId) queryParams.merchantId = params.merchantId;
    if (params.fromUtc) queryParams.fromUtc = params.fromUtc;
    if (params.toUtc) queryParams.toUtc = params.toUtc;
    if (params.sortDirection) queryParams.sortDirection = params.sortDirection;

    const { data } = await apiClient.get<PagedResult<AdminAuditLogSummaryDto>>(
      '/api/v1/admin/audit-logs',
      { params: queryParams, signal },
    );
    return data;
  },

  async getAuditLogDetails(id: string, signal?: AbortSignal): Promise<AdminAuditLogDetailsDto> {
    const { data } = await apiClient.get<AdminAuditLogDetailsDto>(
      `/api/v1/admin/audit-logs/${encodeURIComponent(id)}`,
      { signal },
    );
    return data;
  },

  async listOutboxMessages(
    params: AdminListOutboxParams = {},
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminOutboxSummaryDto>> {
    const queryParams: Record<string, string | number> = {
      pageSize: params.pageSize ?? 25,
    };
    if (params.cursor) queryParams.cursor = params.cursor;
    if (params.search?.trim()) queryParams.search = params.search.trim();
    if (params.status) queryParams.status = params.status;
    if (params.eventType?.trim()) queryParams.eventType = params.eventType.trim();
    if (params.fromUtc) queryParams.fromUtc = params.fromUtc;
    if (params.toUtc) queryParams.toUtc = params.toUtc;
    if (params.sortDirection) queryParams.sortDirection = params.sortDirection;

    const { data } = await apiClient.get<PagedResult<AdminOutboxSummaryDto>>(
      '/api/v1/admin/outbox',
      { params: queryParams, signal },
    );
    return data;
  },

  async getOutboxMessageDetails(id: string, signal?: AbortSignal): Promise<AdminOutboxDetailsDto> {
    const { data } = await apiClient.get<AdminOutboxDetailsDto>(
      `/api/v1/admin/outbox/${encodeURIComponent(id)}`,
      { signal },
    );
    return data;
  },

  async listReconciliations(
    params: AdminListReconciliationParams = {},
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminReconciliationSummaryDto>> {
    const queryParams: Record<string, string | number> = {
      pageSize: params.pageSize ?? 25,
    };
    if (params.cursor) queryParams.cursor = params.cursor;
    if (params.search?.trim()) queryParams.search = params.search.trim();
    if (params.provider?.trim()) queryParams.provider = params.provider.trim();
    if (params.result) queryParams.result = params.result;
    if (params.merchantId) queryParams.merchantId = params.merchantId;
    if (params.fromUtc) queryParams.fromUtc = params.fromUtc;
    if (params.toUtc) queryParams.toUtc = params.toUtc;
    if (params.sortDirection) queryParams.sortDirection = params.sortDirection;

    const { data } = await apiClient.get<PagedResult<AdminReconciliationSummaryDto>>(
      '/api/v1/admin/reconciliation',
      { params: queryParams, signal },
    );
    return data;
  },

  async getReconciliationDetails(
    id: string,
    signal?: AbortSignal,
  ): Promise<AdminReconciliationDetailsDto> {
    const { data } = await apiClient.get<AdminReconciliationDetailsDto>(
      `/api/v1/admin/reconciliation/${encodeURIComponent(id)}`,
      { signal },
    );
    return data;
  },

  async getWorkersHealth(signal?: AbortSignal): Promise<AdminWorkersHealthResponseDto> {
    const { data } = await apiClient.get<AdminWorkersHealthResponseDto>(
      '/api/v1/admin/workers/health',
      { signal },
    );
    return data;
  },
};

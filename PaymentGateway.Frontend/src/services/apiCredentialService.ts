import { apiClient } from './apiClient';
import { merchantService } from './merchantService';
import type {
  AdminApiCredentialDetailsDto,
  AdminApiCredentialSummaryDto,
  AdminListApiCredentialsParams,
  ApiCredentialDto,
  CreateApiCredentialRequest,
  CreatedApiCredentialDto,
  PagedResult,
  RotateApiCredentialRequest,
} from '../types/gateway';

export const apiCredentialService = {
  async listAdminCredentials(
    params: AdminListApiCredentialsParams = {},
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminApiCredentialSummaryDto>> {
    const queryParams: Record<string, string | number> = {
      pageSize: params.pageSize ?? 25,
    };

    if (params.cursor) queryParams.cursor = params.cursor;
    if (params.search?.trim()) queryParams.search = params.search.trim();
    if (params.merchantId) queryParams.merchantId = params.merchantId;
    if (params.environment) queryParams.environment = params.environment;
    if (params.status) queryParams.status = params.status;
    if (params.sortDirection) queryParams.sortDirection = params.sortDirection;

    const { data } = await apiClient.get<PagedResult<AdminApiCredentialSummaryDto>>(
      '/api/v1/admin/api-credentials',
      {
        params: queryParams,
        signal,
      },
    );
    return data;
  },

  async getAdminCredentialDetails(
    credentialPublicId: string,
    signal?: AbortSignal,
  ): Promise<AdminApiCredentialDetailsDto> {
    const { data } = await apiClient.get<AdminApiCredentialDetailsDto>(
      `/api/v1/admin/api-credentials/${encodeURIComponent(credentialPublicId)}`,
      { signal },
    );
    return data;
  },

  async generateCredential(
    merchantPublicId: string,
    request: CreateApiCredentialRequest,
  ): Promise<CreatedApiCredentialDto> {
    return merchantService.generateCredential(merchantPublicId, request);
  },

  async revokeCredential(credentialPublicId: string): Promise<ApiCredentialDto> {
    const { data } = await apiClient.post<ApiCredentialDto>(
      `/api/v1/admin/api-credentials/${encodeURIComponent(credentialPublicId)}/revoke`,
    );
    return data;
  },

  async rotateCredential(
    credentialPublicId: string,
    request?: RotateApiCredentialRequest,
  ): Promise<CreatedApiCredentialDto> {
    const { data } = await apiClient.post<CreatedApiCredentialDto>(
      `/api/v1/admin/api-credentials/${encodeURIComponent(credentialPublicId)}/rotate`,
      request ?? {},
    );
    return data;
  },

  async listOwnMerchantCredentials(signal?: AbortSignal): Promise<ApiCredentialDto[]> {
    return merchantService.listOwnMerchantCredentials(signal);
  },
};

import { apiClient } from './apiClient';
import type {
  ApiCredentialDto,
  AuthenticatedMerchantProfileDto,
  CreateApiCredentialRequest,
  CreatedApiCredentialDto,
  CreateMerchantRequest,
  MerchantDto,
  PagedResult,
  RotateApiCredentialRequest,
  UpdateMerchantRequest,
} from '../types/gateway';

export const merchantService = {
  async listMerchants(
    pageSize = 25,
    cursor?: string | null,
    signal?: AbortSignal,
  ): Promise<PagedResult<MerchantDto>> {
    const { data } = await apiClient.get<PagedResult<MerchantDto>>('/api/v1/admin/merchants', {
      params: { pageSize, cursor: cursor || undefined },
      signal,
    });
    return data;
  },

  async getMerchant(publicId: string, signal?: AbortSignal): Promise<MerchantDto> {
    const { data } = await apiClient.get<MerchantDto>(`/api/v1/admin/merchants/${publicId}`, {
      signal,
    });
    return data;
  },

  async createMerchant(request: CreateMerchantRequest): Promise<MerchantDto> {
    const { data } = await apiClient.post<MerchantDto>('/api/v1/admin/merchants', request);
    return data;
  },

  async updateMerchant(publicId: string, request: UpdateMerchantRequest): Promise<MerchantDto> {
    const { data } = await apiClient.put<MerchantDto>(`/api/v1/admin/merchants/${publicId}`, request);
    return data;
  },

  async activateMerchant(publicId: string): Promise<MerchantDto> {
    const { data } = await apiClient.post<MerchantDto>(`/api/v1/admin/merchants/${publicId}/activate`);
    return data;
  },

  async deactivateMerchant(publicId: string): Promise<MerchantDto> {
    const { data } = await apiClient.post<MerchantDto>(`/api/v1/admin/merchants/${publicId}/deactivate`);
    return data;
  },

  async listMerchantCredentials(
    merchantPublicId: string,
    signal?: AbortSignal,
  ): Promise<ApiCredentialDto[]> {
    const { data } = await apiClient.get<ApiCredentialDto[]>(
      `/api/v1/admin/merchants/${merchantPublicId}/credentials`,
      { signal },
    );
    return data;
  },

  async generateCredential(
    merchantPublicId: string,
    request: CreateApiCredentialRequest,
  ): Promise<CreatedApiCredentialDto> {
    const { data } = await apiClient.post<CreatedApiCredentialDto>(
      `/api/v1/admin/merchants/${merchantPublicId}/credentials`,
      request,
    );
    return data;
  },

  async revokeCredential(credentialPublicId: string): Promise<ApiCredentialDto> {
    const { data } = await apiClient.post<ApiCredentialDto>(
      `/api/v1/admin/credentials/${credentialPublicId}/revoke`,
    );
    return data;
  },

  async rotateCredential(
    credentialPublicId: string,
    request?: RotateApiCredentialRequest,
  ): Promise<CreatedApiCredentialDto> {
    const { data } = await apiClient.post<CreatedApiCredentialDto>(
      `/api/v1/admin/credentials/${credentialPublicId}/rotate`,
      request ?? {},
    );
    return data;
  },

  async getAuthenticatedMerchantProfile(
    signal?: AbortSignal,
  ): Promise<AuthenticatedMerchantProfileDto> {
    const { data } = await apiClient.get<AuthenticatedMerchantProfileDto>('/api/v1/merchant/me', {
      signal,
    });
    return data;
  },

  async listOwnMerchantCredentials(signal?: AbortSignal): Promise<ApiCredentialDto[]> {
    const { data } = await apiClient.get<ApiCredentialDto[]>('/api/v1/merchant/credentials', {
      signal,
    });
    return data;
  },
};

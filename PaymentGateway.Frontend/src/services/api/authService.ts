import type { AuthenticatedMerchantProfileDto, MerchantDto, PagedResult } from '../../types/gateway';
import type {
  AdminResetUserMfaRequest,
  AdminRoleName,
  AdminUserSummaryDto,
  AuthLoginResponseDtoLike,
  ChangePasswordRequest,
  ConfirmMfaEnrollmentRequest,
  CurrentAdminUserDto,
  ForgotPasswordRequest,
  LoginAdminAccountRequest,
  MfaChallengeVerifyRequest,
  MfaEnrollmentSetupDto,
  MfaReauthActionRequest,
  MfaRecoveryCodesResponseDto,
  MfaStatusDto,
  ResetPasswordRequest,
} from './authServiceTypes';
import { API_ENDPOINTS } from './apiConfig';
import { axiosInstance, readCookieValue } from './axiosInstance';

export type BackendRole = AdminRoleName | 'Merchant';

export interface AuthenticatedUser {
  actorId: string;
  displayName: string;
  email?: string;
  roles: BackendRole[];
  permissions: string[];
  scopes: string[];
  mustChangePassword?: boolean;
  merchantProfile: AuthenticatedMerchantProfileDto | null;
}

let inFlightRefreshPromise: Promise<AuthLoginResponseDtoLike> | null = null;

export const authService = {
  async loginWithPassword(
    request: LoginAdminAccountRequest,
    signal?: AbortSignal,
  ): Promise<AuthLoginResponseDtoLike> {
    const { data } = await axiosInstance.post<AuthLoginResponseDtoLike>(
      API_ENDPOINTS.authLogin,
      {
        email: request.email.trim(),
        password: request.password,
      },
      { signal, withCredentials: true },
    );

    if (!data?.user?.email || (!data.accessToken && !(data.requiresMfa && data.mfaChallengeToken))) {
      throw new Error('Malformed login response returned by backend.');
    }

    return data;
  },

  async verifyMfaChallenge(
    request: MfaChallengeVerifyRequest,
    signal?: AbortSignal,
  ): Promise<AuthLoginResponseDtoLike> {
    const { data } = await axiosInstance.post<AuthLoginResponseDtoLike>(
      API_ENDPOINTS.authMfaVerify,
      {
        challengeToken: request.challengeToken,
        code: request.code.trim(),
        isRecoveryCode: Boolean(request.isRecoveryCode),
      },
      { signal, withCredentials: true },
    );

    if (!data?.accessToken || !data.user?.email) {
      throw new Error('Malformed MFA verification response returned by backend.');
    }

    return data;
  },

  async getMfaStatus(signal?: AbortSignal): Promise<MfaStatusDto> {
    const { data } = await axiosInstance.get<MfaStatusDto>(API_ENDPOINTS.authMfaStatus, { signal });
    return data;
  },

  async beginMfaEnrollment(): Promise<MfaEnrollmentSetupDto> {
    const { data } = await axiosInstance.post<MfaEnrollmentSetupDto>(API_ENDPOINTS.authMfaEnroll);
    return data;
  },

  async confirmMfaEnrollment(request: ConfirmMfaEnrollmentRequest): Promise<MfaRecoveryCodesResponseDto> {
    const { data } = await axiosInstance.post<MfaRecoveryCodesResponseDto>(
      API_ENDPOINTS.authMfaEnrollConfirm,
      { code: request.code.trim() },
    );
    return data;
  },

  async regenerateRecoveryCodes(request: MfaReauthActionRequest): Promise<MfaRecoveryCodesResponseDto> {
    const { data } = await axiosInstance.post<MfaRecoveryCodesResponseDto>(
      API_ENDPOINTS.authMfaRecoveryRegenerate,
      request,
    );
    return data;
  },

  async disableMfa(request: MfaReauthActionRequest): Promise<string> {
    const { data } = await axiosInstance.post<{ message: string }>(
      API_ENDPOINTS.authMfaDisable,
      request,
    );
    return data.message;
  },

  async listAdminUsers(signal?: AbortSignal): Promise<AdminUserSummaryDto[]> {
    const { data } = await axiosInstance.get<AdminUserSummaryDto[]>(API_ENDPOINTS.adminUsers, { signal });
    return data;
  },

  async resetAdminUserMfa(userId: string, request: AdminResetUserMfaRequest): Promise<string> {
    const { data } = await axiosInstance.post<{ message: string }>(
      API_ENDPOINTS.adminUserResetMfa(userId),
      request,
    );
    return data.message;
  },

  async refreshSession(
    csrfToken?: string | null,
    signal?: AbortSignal,
  ): Promise<AuthLoginResponseDtoLike> {
    if (!signal && inFlightRefreshPromise) {
      return inFlightRefreshPromise;
    }

    const tokenToSend = csrfToken ?? readCookieValue('pg_csrf_token');
    const executeRefresh = async (): Promise<AuthLoginResponseDtoLike> => {
      const { data } = await axiosInstance.post<AuthLoginResponseDtoLike>(
        API_ENDPOINTS.authRefresh,
        {},
        {
          withCredentials: true,
          headers: tokenToSend ? { 'X-CSRF-Token': tokenToSend } : undefined,
          signal,
        },
      );

      if (!data?.accessToken || !data.user?.email) {
        throw new Error('Malformed refresh response returned by backend.');
      }

      return data;
    };

    if (signal) {
      return executeRefresh();
    }

    const promise = executeRefresh().finally(() => {
      if (inFlightRefreshPromise === promise) {
        inFlightRefreshPromise = null;
      }
    });
    inFlightRefreshPromise = promise;
    return promise;
  },

  async logoutSession(csrfToken?: string | null): Promise<void> {
    const tokenToSend = csrfToken ?? readCookieValue('pg_csrf_token');
    try {
      await axiosInstance.post(
        API_ENDPOINTS.authLogout,
        {},
        {
          withCredentials: true,
          headers: tokenToSend ? { 'X-CSRF-Token': tokenToSend } : undefined,
        },
      );
    } catch {
      // Clear local auth state even if logout request fails on expired network
    }
  },

  async getCurrentAdminUser(signal?: AbortSignal): Promise<CurrentAdminUserDto> {
    const { data } = await axiosInstance.get<CurrentAdminUserDto>(API_ENDPOINTS.authMe, {
      signal,
    });
    return data;
  },

  async changePassword(request: ChangePasswordRequest): Promise<string> {
    const { data } = await axiosInstance.post<{ message: string }>(
      API_ENDPOINTS.authChangePassword,
      request,
    );
    return data.message;
  },

  async forgotPassword(request: ForgotPasswordRequest): Promise<string> {
    const { data } = await axiosInstance.post<{ message: string }>(
      API_ENDPOINTS.authForgotPassword,
      { email: request.email.trim() },
    );
    return data.message;
  },

  async resetPassword(request: ResetPasswordRequest): Promise<string> {
    const { data } = await axiosInstance.post<{ message: string }>(
      API_ENDPOINTS.authResetPassword,
      request,
    );
    return data.message;
  },

  async verifyAdminProvisioningKey(
    adminKey: string,
    signal?: AbortSignal,
  ): Promise<void> {
    const trimmed = adminKey.trim();
    if (!trimmed) {
      throw new Error('Admin provisioning key is required.');
    }

    await axiosInstance.get<PagedResult<MerchantDto>>(API_ENDPOINTS.adminMerchants, {
      params: { pageSize: 1 },
      headers: { 'X-Admin-Key': trimmed },
      signal,
    });
  },

  async verifyMerchantApiKey(
    merchantApiKey: string,
    signal?: AbortSignal,
  ): Promise<AuthenticatedMerchantProfileDto> {
    const trimmed = merchantApiKey.trim();
    if (!trimmed) {
      throw new Error('Merchant API key is required.');
    }

    const { data } = await axiosInstance.get<AuthenticatedMerchantProfileDto>(
      API_ENDPOINTS.merchantMe,
      {
        headers: { Authorization: `Bearer ${trimmed}` },
        signal,
      },
    );

    if (!data || !data.merchantPublicId || !Array.isArray(data.scopes)) {
      throw new Error('Malformed authentication profile returned by backend.');
    }

    return data;
  },

  async checkSessionRestorationSupported(
    adminKey: string | null,
    merchantKey: string | null,
    signal?: AbortSignal,
  ): Promise<{
    restoredAdminJwt?: AuthLoginResponseDtoLike;
    restoredMerchant?: AuthenticatedMerchantProfileDto;
  }> {
    let restoredAdminJwt: AuthLoginResponseDtoLike | undefined;
    let restoredMerchant: AuthenticatedMerchantProfileDto | undefined;

    // Only attempt cookie-backed refresh if a CSRF cookie indicates an active browser refresh session
    if (!adminKey && readCookieValue('pg_csrf_token')) {
      restoredAdminJwt = await this.refreshSession(undefined, signal);
    } else if (adminKey) {
      await this.verifyAdminProvisioningKey(adminKey, signal);
    }

    if (merchantKey) {
      restoredMerchant = await this.verifyMerchantApiKey(merchantKey, signal);
    }

    return { restoredAdminJwt, restoredMerchant };
  },
};

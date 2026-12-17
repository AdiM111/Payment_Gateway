import axios, { type AxiosError, type InternalAxiosRequestConfig } from 'axios';
import type { ApiProblemDetails } from '../../types/gateway';
import { API_CONFIG, API_ENDPOINTS } from './apiConfig';
import { isRequestCanceled, normalizeApiError } from './apiErrorHandler';
import { errorMonitor } from '../../utils/errorMonitor';

export interface AuthCredentialSource {
  getAdminJwt?: () => string | null;
  getCsrfToken?: () => string | null;
  getAdminKey: () => string | null;
  getMerchantKey: () => string | null;
  refreshAdminJwt?: () => Promise<string | null>;
  onUnauthorized?: (status: number, url?: string) => void;
  onForbidden?: (status: number, url?: string, detail?: string) => void;
}

let authSource: AuthCredentialSource = {
  getAdminJwt: () => null,
  getCsrfToken: () => null,
  getAdminKey: () => null,
  getMerchantKey: () => null,
};

let handlingUnauthorized = false;

export function configureApiAuth(source: AuthCredentialSource): void {
  authSource = source;
}

export function readCookieValue(name: string): string | null {
  if (typeof document === 'undefined' || !document.cookie) return null;
  const cookies = document.cookie.split(';');
  for (const part of cookies) {
    const trimmed = part.trim();
    if (trimmed.startsWith(`${name}=`)) {
      return decodeURIComponent(trimmed.slice(name.length + 1));
    }
  }
  return null;
}

export const axiosInstance = axios.create({
  baseURL: API_CONFIG.baseUrl,
  timeout: API_CONFIG.timeoutMs,
  withCredentials: true,
  headers: {
    'Content-Type': 'application/json',
  },
});

axiosInstance.interceptors.request.use((config: InternalAxiosRequestConfig) => {
  const correlationId =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID().replace(/-/g, '')
      : `${Date.now()}`;

  config.headers.set(API_CONFIG.correlationHeader, correlationId);

  const url = config.url ?? '';
  const isAdminRoute = url.includes('/api/v1/admin');
  const isAuthRoute = url.includes('/api/v1/auth');
  const isHealthOrSystem = url.startsWith('/health') || url.includes('/api/v1/system');

  if (isAdminRoute || isAuthRoute) {
    const adminJwt = authSource.getAdminJwt?.() ?? null;
    if (adminJwt && !config.headers.has(API_CONFIG.authorizationHeader)) {
      config.headers.set(API_CONFIG.authorizationHeader, `Bearer ${adminJwt}`);
    } else if (isAdminRoute) {
      const adminKey = authSource.getAdminKey();
      if (adminKey && !config.headers.has(API_CONFIG.adminKeyHeader)) {
        config.headers.set(API_CONFIG.adminKeyHeader, adminKey);
      }
    }

    if (url.includes(API_ENDPOINTS.authRefresh) || url.includes(API_ENDPOINTS.authLogout)) {
      const csrf = authSource.getCsrfToken?.() ?? readCookieValue('pg_csrf_token');
      if (csrf && !config.headers.has(API_CONFIG.csrfHeader)) {
        config.headers.set(API_CONFIG.csrfHeader, csrf);
      }
    }
  } else if (!isHealthOrSystem) {
    const merchantKey = authSource.getMerchantKey();
    if (merchantKey && !config.headers.has(API_CONFIG.authorizationHeader)) {
      config.headers.set(API_CONFIG.authorizationHeader, `Bearer ${merchantKey}`);
    }
  }

  return config;
});

interface RetryableRequestConfig extends InternalAxiosRequestConfig {
  _retriedAfterRefresh?: boolean;
  _retriedTransientGet?: boolean;
}

const TRANSIENT_RETRY_STATUSES = new Set([502, 503, 504]);

function isSafeTransientGetRetryEligible(
  config: RetryableRequestConfig | undefined,
  error: AxiosError<ApiProblemDetails>,
): boolean {
  if (!config || config._retriedTransientGet) return false;
  if ((config.method ?? 'get').toLowerCase() !== 'get') return false;
  const status = error.response?.status;
  return status === undefined || TRANSIENT_RETRY_STATUSES.has(status);
}

axiosInstance.interceptors.response.use(
  (response) => response,
  async (error: AxiosError<ApiProblemDetails>) => {
    if (isRequestCanceled(error)) {
      return Promise.reject(error);
    }

    const originalConfig = error.config as RetryableRequestConfig | undefined;
    if (isSafeTransientGetRetryEligible(originalConfig, error) && originalConfig) {
      originalConfig._retriedTransientGet = true;
      await new Promise((resolve) => setTimeout(resolve, 150));
      if (originalConfig.signal?.aborted) {
        return Promise.reject(error);
      }
      return axiosInstance.request(originalConfig);
    }

    const normalized = normalizeApiError(error);
    const requestUrl = originalConfig?.url ?? '';

    const canAttemptRefresh =
      normalized.isUnauthorized &&
      originalConfig &&
      !originalConfig._retriedAfterRefresh &&
      !requestUrl.includes(API_ENDPOINTS.authLogin) &&
      !requestUrl.includes(API_ENDPOINTS.authRefresh) &&
      !requestUrl.includes(API_ENDPOINTS.authLogout) &&
      Boolean(authSource.getAdminJwt?.()) &&
      Boolean(authSource.refreshAdminJwt) &&
      (requestUrl.includes('/api/v1/admin') || requestUrl.includes('/api/v1/auth'));

    if (canAttemptRefresh && originalConfig && authSource.refreshAdminJwt) {
      originalConfig._retriedAfterRefresh = true;
      const newJwt = await authSource.refreshAdminJwt();
      if (newJwt && !originalConfig.signal?.aborted) {
        originalConfig.headers.set(API_CONFIG.authorizationHeader, `Bearer ${newJwt}`);
        return axiosInstance.request(originalConfig);
      }
    }

    if (normalized.isUnauthorized && !handlingUnauthorized) {
      handlingUnauthorized = true;
      try {
        authSource.onUnauthorized?.(normalized.status, requestUrl);
      } finally {
        handlingUnauthorized = false;
      }
    } else if (normalized.isForbidden) {
      authSource.onForbidden?.(normalized.status, requestUrl, normalized.message);
    }

    errorMonitor.recordApiError({
      message: normalized.message,
      status: normalized.status,
      correlationId: normalized.correlationId,
      url: requestUrl,
    });

    return Promise.reject(normalized);
  },
);

export function createIdempotencyKey(prefix = 'ui'): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return `${prefix}_${crypto.randomUUID().replace(/-/g, '')}`;
  }
  return `${prefix}_${Date.now()}_${Math.random().toString(36).slice(2, 10)}`;
}

import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AxiosAdapter, InternalAxiosRequestConfig } from 'axios';
import { API_CONFIG } from '../services/api/apiConfig';
import { ApiError, isRequestCanceled } from '../services/api/apiErrorHandler';
import { authService } from '../services/api/authService';
import { axiosInstance, configureApiAuth } from '../services/api/axiosInstance';

function createCapturingAdapter() {
  const captured: InternalAxiosRequestConfig[] = [];
  const adapter: AxiosAdapter = async (config) => {
    captured.push(config);
    return {
      data: { items: [] },
      status: 200,
      statusText: 'OK',
      headers: {},
      config,
    };
  };
  return { captured, adapter };
}

describe('Centralized API configuration, interceptors & error handling', () => {
  beforeEach(() => {
    configureApiAuth({
      getAdminKey: () => 'adm_secret_test',
      getMerchantKey: () => 'pg_test_merchant.secret',
    });
  });

  it('applies configured baseURL, timeout, X-Admin-Key, and X-Correlation-Id on admin routes', async () => {
    const { captured, adapter } = createCapturingAdapter();

    await axiosInstance.get('/api/v1/admin/merchants', { adapter });

    expect(captured).toHaveLength(1);
    expect(captured[0].baseURL).toBe(API_CONFIG.baseUrl);
    expect(captured[0].timeout).toBe(API_CONFIG.timeoutMs);
    expect(captured[0].headers.get('X-Admin-Key')).toBe('adm_secret_test');
    expect(captured[0].headers.get('Authorization')).toBeUndefined();
    expect(captured[0].headers.get('X-Correlation-Id')).toBeTruthy();
  });

  it('attaches Bearer token on merchant routes without leaking X-Admin-Key', async () => {
    const { captured, adapter } = createCapturingAdapter();

    await axiosInstance.get('/api/v1/payments', { adapter });

    expect(captured).toHaveLength(1);
    expect(captured[0].headers.get('Authorization')).toBe('Bearer pg_test_merchant.secret');
    expect(captured[0].headers.get('X-Admin-Key')).toBeUndefined();
  });

  it('omits auth headers on /health and /api/v1/system routes', async () => {
    const { captured, adapter } = createCapturingAdapter();

    await axiosInstance.get('/health/live', { adapter });
    await axiosInstance.get('/api/v1/system/info', { adapter });

    expect(captured).toHaveLength(2);
    expect(captured[0].headers.get('Authorization')).toBeUndefined();
    expect(captured[1].headers.get('X-Admin-Key')).toBeUndefined();
  });

  it('handles 401 and prevents re-entrant unauthorized loops', async () => {
    let reentrantCall = false;
    const onUnauthorized = vi.fn(() => {
      reentrantCall = true;
    });

    configureApiAuth({
      getAdminKey: () => 'expired_key',
      getMerchantKey: () => null,
      onUnauthorized,
    });

    const mockAdapter: AxiosAdapter = async (config) => {
      return Promise.reject({
        isAxiosError: true,
        config,
        response: {
          status: 401,
          statusText: 'Unauthorized',
          headers: {},
          config,
          data: {
            title: 'Unauthorized',
            status: 401,
            detail: 'Invalid provisioning key.',
            errorCode: 'INVALID_ADMIN_KEY',
            correlationId: 'corr-123',
          },
        },
      });
    };

    await expect(
      axiosInstance.get('/api/v1/admin/merchants', { adapter: mockAdapter }),
    ).rejects.toMatchObject({
      name: 'ApiError',
      status: 401,
      isUnauthorized: true,
      isForbidden: false,
      message: 'Invalid provisioning key.',
      errorCode: 'INVALID_ADMIN_KEY',
    } satisfies Partial<ApiError>);

    expect(reentrantCall).toBe(true);
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
    expect(onUnauthorized).toHaveBeenCalledWith(401, '/api/v1/admin/merchants');
  });

  it('distinguishes 403 Forbidden without invoking onUnauthorized', async () => {
    const onUnauthorized = vi.fn();
    const onForbidden = vi.fn();

    configureApiAuth({
      getAdminKey: () => null,
      getMerchantKey: () => 'pg_limited.secret',
      onUnauthorized,
      onForbidden,
    });

    const mockAdapter: AxiosAdapter = async (config) => {
      return Promise.reject({
        isAxiosError: true,
        config,
        response: {
          status: 403,
          statusText: 'Forbidden',
          headers: {},
          config,
          data: {
            title: 'Insufficient permissions.',
            status: 403,
            detail: 'The API credential lacks refunds:write.',
          },
        },
      });
    };

    await expect(
      axiosInstance.post('/api/v1/payments/pay_1/refunds', {}, { adapter: mockAdapter }),
    ).rejects.toMatchObject({
      status: 403,
      isUnauthorized: false,
      isForbidden: true,
    });

    expect(onUnauthorized).not.toHaveBeenCalled();
    expect(onForbidden).toHaveBeenCalledWith(
      403,
      '/api/v1/payments/pay_1/refunds',
      'The API credential lacks refunds:write.',
    );
  });

  it('identifies request cancellations and rejects malformed merchant auth profiles', async () => {
    expect(isRequestCanceled({ name: 'CanceledError' })).toBe(true);
    expect(isRequestCanceled(new Error('network down'))).toBe(false);

    vi.spyOn(axiosInstance, 'get').mockResolvedValueOnce({ data: {} });
    await expect(authService.verifyMerchantApiKey('pg_test_123.secret')).rejects.toThrow(
      'Malformed authentication profile returned by backend.',
    );
  });

  it('retries idempotent GET requests once on 503 transient errors but never retries POST mutations', async () => {
    let getCalls = 0;
    const getAdapter: AxiosAdapter = async (config) => {
      getCalls++;
      if (getCalls === 1) {
        return Promise.reject({
          isAxiosError: true,
          config,
          response: {
            status: 503,
            statusText: 'Service Unavailable',
            headers: {},
            config,
            data: { title: 'Transient', status: 503 },
          },
        });
      }
      return { data: { ok: true }, status: 200, statusText: 'OK', headers: {}, config };
    };

    const getRes = await axiosInstance.get('/api/v1/system/info', { adapter: getAdapter });
    expect(getCalls).toBe(2);
    expect(getRes.data).toEqual({ ok: true });

    let postCalls = 0;
    const postAdapter: AxiosAdapter = async (config) => {
      postCalls++;
      return Promise.reject({
        isAxiosError: true,
        config,
        response: {
          status: 503,
          statusText: 'Service Unavailable',
          headers: {},
          config,
          data: { title: 'Transient', status: 503 },
        },
      });
    };

    await expect(
      axiosInstance.post('/api/v1/payments', {}, { adapter: postAdapter }),
    ).rejects.toMatchObject({ status: 503 });
    expect(postCalls).toBe(1);
  });

  it('does not issue phantom GET retry when request AbortSignal aborts during transient backoff', async () => {
    const controller = new AbortController();
    let attempts = 0;

    const adapter: AxiosAdapter = async (config) => {
      attempts++;
      setTimeout(() => controller.abort(), 10);
      return Promise.reject({
        isAxiosError: true,
        config,
        response: {
          status: 503,
          statusText: 'Service Unavailable',
          headers: {},
          config,
          data: { title: 'Transient', status: 503 },
        },
      });
    };

    await expect(
      axiosInstance.get('/api/v1/system/info', { adapter, signal: controller.signal }),
    ).rejects.toBeDefined();

    expect(attempts).toBe(1);
  });
});

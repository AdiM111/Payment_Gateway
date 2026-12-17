import axios, { type AxiosError } from 'axios';
import type { ApiProblemDetails } from '../../types/gateway';

export class ApiError extends Error {
  public readonly status: number;
  public readonly errorCode?: string;
  public readonly correlationId?: string;
  public readonly validationErrors?: Record<string, string[]>;
  public readonly isUnauthorized: boolean;
  public readonly isForbidden: boolean;

  constructor(
    message: string,
    status: number,
    errorCode?: string,
    correlationId?: string,
    validationErrors?: Record<string, string[]>,
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.errorCode = errorCode;
    this.correlationId = correlationId;
    this.validationErrors = validationErrors;
    this.isUnauthorized = status === 401;
    this.isForbidden = status === 403;
  }
}

export function isRequestCanceled(error: unknown): boolean {
  return (
    axios.isCancel(error) ||
    (typeof error === 'object' &&
      error !== null &&
      ((error as { name?: string }).name === 'CanceledError' ||
        (error as { name?: string }).name === 'AbortError'))
  );
}

export function normalizeApiError(error: AxiosError<ApiProblemDetails>): ApiError {
  const status = error.response?.status ?? 0;
  const data = error.response?.data;

  const validationSummary = data?.errors
    ? Object.values(data.errors).flat().join(' ')
    : undefined;

  let fallbackMessage: string;
  if (status === 401) {
    fallbackMessage =
      data?.detail ||
      'Authentication failed or credential expired (HTTP 401). Please sign in again.';
  } else if (status === 403) {
    fallbackMessage =
      data?.detail ||
      'Access denied (HTTP 403). Your current credential lacks the required backend role or scope.';
  } else if (status === 0) {
    fallbackMessage =
      error.code === 'ECONNABORTED'
        ? 'Request timed out while waiting for the Payment Gateway API.'
        : 'Unable to reach the Payment Gateway API. Check that the backend server is running and CORS allows this origin.';
  } else {
    fallbackMessage = error.message || 'An unexpected API error occurred.';
  }

  const responseHeaders = error.response?.headers as Record<string, unknown> | undefined;
  const headerCorrelationId =
    typeof responseHeaders?.['x-correlation-id'] === 'string'
      ? responseHeaders['x-correlation-id']
      : typeof error.config?.headers?.['X-Correlation-Id'] === 'string'
        ? String(error.config.headers['X-Correlation-Id'])
        : undefined;

  const correlationId = data?.correlationId || headerCorrelationId;
  const message = validationSummary || data?.detail || data?.title || fallbackMessage;

  return new ApiError(message, status, data?.errorCode, correlationId, data?.errors);
}

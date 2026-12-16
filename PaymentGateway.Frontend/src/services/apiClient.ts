// Backward-compatible re-export barrel preserving Phase 7.1 imports.
export { ApiError, isRequestCanceled, normalizeApiError } from './api/apiErrorHandler';
export {
  axiosInstance as apiClient,
  configureApiAuth,
  createIdempotencyKey,
  type AuthCredentialSource,
} from './api/axiosInstance';

export interface PagedResult<T> {
  items: T[];
  pageSize: number;
  nextCursor: string | null;
  hasMore: boolean;
}

export interface ApiProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  errorCode?: string;
  correlationId?: string;
  errors?: Record<string, string[]>;
}

export interface MerchantDto {
  publicId: string;
  name: string;
  status: string;
  allowedCurrencies: string[];
  defaultProvider: string | null;
  maxPaymentAmountMinorUnits: number | null;
  allowedReturnDomains: string[];
  createdAtUtc: string;
  updatedAtUtc: string | null;
  contactPerson?: string | null;
  email?: string | null;
  phone?: string | null;
  businessAddress?: string | null;
  businessType?: string | null;
}

export interface CreateMerchantRequest {
  name: string;
  allowedCurrencies: string[];
  defaultProvider?: string | null;
  maxPaymentAmountMinorUnits?: number | null;
  allowedReturnDomains?: string[] | null;
  contactPerson?: string | null;
  email?: string | null;
  phone?: string | null;
  businessAddress?: string | null;
  businessType?: string | null;
}

export interface UpdateMerchantRequest {
  name: string;
  allowedCurrencies: string[];
  defaultProvider?: string | null;
  maxPaymentAmountMinorUnits?: number | null;
  allowedReturnDomains?: string[] | null;
  contactPerson?: string | null;
  email?: string | null;
  phone?: string | null;
  businessAddress?: string | null;
  businessType?: string | null;
}

export type MerchantSortField = 'createdAtUtc' | 'updatedAtUtc' | 'name' | 'status';

export interface AdminListMerchantsParams {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  status?: string;
  fromUtc?: string;
  toUtc?: string;
  sortBy?: MerchantSortField;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminMerchantPaymentSummaryDto {
  merchantPublicId: string;
  merchantName: string;
  merchantStatus: string;
  fromUtc: string | null;
  toUtc: string | null;
  totalPayments: number;
  successfulPayments: number;
  failedPayments: number;
  pendingPayments: number;
  cancelledPayments: number;
  paymentSuccessRate: number | null;
  totalRefunds: number;
  succeededRefunds: number;
  pendingRefunds: number;
  failedRefunds: number;
  cancelledRefunds: number;
  lastPaymentAtUtc: string | null;
  volumeByCurrency: DashboardCurrencyVolumeDto[];
  refundsByCurrency: DashboardCurrencyRefundDto[];
}

export interface AuthenticatedMerchantProfileDto {
  merchantPublicId: string;
  name: string;
  status: string;
  allowedCurrencies: string[];
  credentialPublicId: string;
  scopes: string[];
}

export type CredentialEnvironment = 'Test' | 'Live';

export interface ApiCredentialDto {
  publicId: string;
  merchantPublicId: string;
  name: string;
  keyPrefix: string;
  scopes: string[];
  isActive: boolean;
  createdAtUtc: string;
  expiresAtUtc: string | null;
  revokedAtUtc: string | null;
  lastUsedAtUtc: string | null;
}

export interface CreatedApiCredentialDto {
  credential: ApiCredentialDto;
  plaintextApiKey: string;
}

export interface CreateApiCredentialRequest {
  name: string;
  scopes: string[];
  expiresAtUtc?: string | null;
  environment?: CredentialEnvironment | null;
}

export interface RotateApiCredentialRequest {
  name?: string | null;
  scopes?: string[] | null;
  expiresAtUtc?: string | null;
  environment?: CredentialEnvironment | null;
}

export interface AdminApiCredentialSummaryDto {
  publicId: string;
  merchantPublicId: string;
  merchantName: string;
  name: string;
  keyPrefix: string;
  maskedKey: string;
  environment: CredentialEnvironment | string;
  scopes: string[];
  status: 'Active' | 'Revoked' | 'Expired' | string;
  isActive: boolean;
  createdAtUtc: string;
  expiresAtUtc: string | null;
  revokedAtUtc: string | null;
  lastUsedAtUtc: string | null;
}

export interface AdminCredentialAuditEventDto {
  action: string;
  outcome: string;
  actor: string;
  correlationId: string | null;
  occurredAtUtc: string;
  details: string | null;
}

export interface AdminApiCredentialDetailsDto {
  publicId: string;
  merchantPublicId: string;
  merchantName: string;
  merchantStatus: string;
  name: string;
  keyPrefix: string;
  maskedKey: string;
  environment: CredentialEnvironment | string;
  scopes: string[];
  status: 'Active' | 'Revoked' | 'Expired' | string;
  isActive: boolean;
  createdAtUtc: string;
  expiresAtUtc: string | null;
  revokedAtUtc: string | null;
  lastUsedAtUtc: string | null;
  auditEvents: AdminCredentialAuditEventDto[];
}

export interface AdminListApiCredentialsParams {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  merchantId?: string;
  environment?: string;
  status?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface PaymentAttemptDto {
  publicId: string;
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

export interface ProviderCheckoutSessionDto {
  provider: string;
  orderId: string;
  publishableKeyId: string;
  amountMinorUnits: number;
  currency: string;
  checkoutScriptUrl: string;
  mode: string;
}

export interface VerifyPaymentRequest {
  providerOrderId: string;
  providerPaymentId: string;
  providerSignature: string;
}

export interface PaymentDto {
  publicId: string;
  merchantReference: string | null;
  amount: number;
  currency: string;
  capturedAmount: number;
  refundedAmount: number;
  status: string;
  provider: string;
  providerReference: string | null;
  providerStatus: string | null;
  description: string | null;
  returnUrl: string | null;
  nextActionUrl: string | null;
  metadata: Record<string, string> | null;
  failureCode: string | null;
  failureReason: string | null;
  createdAtUtc: string;
  authorizedAtUtc: string | null;
  capturedAtUtc: string | null;
  cancelledAtUtc: string | null;
  failedAtUtc: string | null;
  attempts: PaymentAttemptDto[];
  isSimulatedProvider: boolean;
  providerOrderId?: string | null;
  checkout?: ProviderCheckoutSessionDto | null;
}

export interface CreatePaymentRequest {
  amount: number;
  currency: string;
  merchantReference?: string | null;
  description?: string | null;
  returnUrl?: string | null;
  metadata?: Record<string, string> | null;
  captureImmediately?: boolean;
}

export interface CapturePaymentRequest {
  amount?: number | null;
}

export interface CancelPaymentRequest {
  reason?: string | null;
}

export interface ListPaymentsQuery {
  pageSize?: number;
  cursor?: string | null;
  status?: string;
  fromUtc?: string;
  toUtc?: string;
  merchantReference?: string;
}

export interface RefundDto {
  publicId: string;
  paymentPublicId: string;
  amount: number;
  currency: string;
  status: string;
  provider: string;
  providerReference: string | null;
  providerStatus: string | null;
  merchantReference: string | null;
  reason: string | null;
  metadata: Record<string, string> | null;
  failureCode: string | null;
  failureReason: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  completedAtUtc: string | null;
  isSimulatedProvider: boolean;
}

export interface CreateRefundRequest {
  amount?: number | null;
  reason?: string | null;
  merchantReference?: string | null;
  metadata?: Record<string, string> | null;
}

export interface CreateWebhookEndpointRequest {
  url: string;
  subscribedEvents: string[];
}

export interface MerchantWebhookEndpointDto {
  publicId: string;
  url: string;
  status: string;
  subscribedEvents: string[];
  consecutiveFailures: number;
  createdAtUtc: string;
  pausedAtUtc: string | null;
  updatedAtUtc: string | null;
}

export interface CreatedMerchantWebhookEndpointDto {
  endpoint: MerchantWebhookEndpointDto;
  signingSecret: string;
}

export interface RotatedWebhookSecretDto {
  endpointPublicId: string;
  newSigningSecret: string;
  rotatedAtUtc: string;
}

export interface WebhookDeliveryDto {
  deliveryId: string;
  endpointPublicId: string;
  eventType: string;
  status: string;
  attemptCount: number;
  maxAttempts: number;
  lastResponseStatusCode: number | null;
  responseClass: string | null;
  lastError: string | null;
  createdAtUtc: string;
  nextAttemptAtUtc: string | null;
  deliveredAtUtc: string | null;
}

export const GATEWAY_SCOPES = [
  'payments:read',
  'payments:write',
  'refunds:read',
  'refunds:write',
  'webhooks:read',
  'webhooks:write',
] as const;

export const PAYMENT_STATUSES = [
  'Created',
  'RequiresAction',
  'Processing',
  'Authorized',
  'Captured',
  'Failed',
  'Cancelled',
  'PartiallyRefunded',
  'Refunded',
] as const;

export const WEBHOOK_EVENT_TYPES = [
  'payment.authorized',
  'payment.captured',
  'payment.failed',
  'payment.cancelled',
  'payment.reconciliation_required',
  'refund.succeeded',
  'refund.pending',
  'refund.processing',
  'refund.failed',
  'refund.reconciliation_required',
  '*',
] as const;


export interface AdminListPaymentsQuery {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  status?: string;
  merchantId?: string;
  currency?: string;
  minAmount?: number | null;
  maxAmount?: number | null;
  fromUtc?: string;
  toUtc?: string;
  sortBy?: 'createdAtUtc' | 'amount' | 'status';
  sortDirection?: 'asc' | 'desc';
}

export interface AdminPaymentSummaryDto {
  publicId: string;
  merchantPublicId: string;
  merchantName: string;
  merchantReference: string | null;
  amount: number;
  currency: string;
  capturedAmount: number;
  refundedAmount: number;
  status: string;
  provider: string;
  providerReference: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  isSimulatedProvider: boolean;
}

export interface AdminIdempotencyInfoDto {
  operation: string;
  status: string;
  responseStatusCode: number | null;
  createdAtUtc: string;
  expiresAtUtc: string;
  completedAtUtc: string | null;
}

export interface AdminPaymentEventDto {
  source: string;
  eventType: string;
  outcome: string;
  occurredAtUtc: string;
  referenceId: string | null;
}

export interface AdminPaymentDetailsDto {
  publicId: string;
  merchantPublicId: string;
  merchantName: string;
  merchantStatus: string;
  merchantReference: string | null;
  amount: number;
  currency: string;
  capturedAmount: number;
  refundedAmount: number;
  status: string;
  provider: string;
  providerReference: string | null;
  providerStatus: string | null;
  description: string | null;
  failureCode: string | null;
  failureReason: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  authorizedAtUtc: string | null;
  capturedAtUtc: string | null;
  cancelledAtUtc: string | null;
  failedAtUtc: string | null;
  isSimulatedProvider: boolean;
  idempotency: AdminIdempotencyInfoDto | null;
  attempts: PaymentAttemptDto[];
  refunds: RefundDto[];
  events: AdminPaymentEventDto[];
}

export interface AdminListTransactionsQuery {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  status?: string;
  operation?: string;
  merchantId?: string;
  paymentId?: string;
  minAmount?: number | null;
  maxAmount?: number | null;
  fromUtc?: string;
  toUtc?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminTransactionDto {
  transactionReference: string;
  attemptNumber: number;
  paymentPublicId: string;
  merchantReference: string | null;
  merchantPublicId: string;
  merchantName: string;
  operation: string;
  amount: number;
  currency: string;
  status: string;
  provider: string;
  providerReference: string | null;
  failureCode: string | null;
  failureMessage: string | null;
  startedAtUtc: string;
  completedAtUtc: string | null;
}


export interface AdminListRefundsQuery {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  status?: string;
  merchantId?: string;
  paymentId?: string;
  fromUtc?: string;
  toUtc?: string;
  sortBy?: 'createdAtUtc' | 'amount' | 'status';
  sortDirection?: 'asc' | 'desc';
}

export interface CurrencyRefundTotalDto {
  currency: string;
  totalAmountMinorUnits: number;
  succeededAmountMinorUnits: number;
  count: number;
}

export interface AdminRefundSummaryDto {
  publicId: string;
  paymentPublicId: string;
  merchantPublicId: string;
  merchantName: string;
  amount: number;
  currency: string;
  status: string;
  reason: string | null;
  merchantReference: string | null;
  provider: string;
  providerReference: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  completedAtUtc: string | null;
  isSimulatedProvider: boolean;
}

export interface AdminRefundPageResult {
  items: AdminRefundSummaryDto[];
  pageSize: number;
  nextCursor: string | null;
  hasMore: boolean;
  totalMatchingCount: number;
  totalsByCurrency: CurrencyRefundTotalDto[];
}

export interface AdminRefundDetailsDto {
  publicId: string;
  paymentPublicId: string;
  merchantPublicId: string;
  merchantName: string;
  merchantStatus: string;
  originalPaymentAmount: number;
  paymentCapturedAmount: number;
  paymentRefundedAmount: number;
  remainingRefundableAmount: number;
  paymentStatus: string;
  amount: number;
  currency: string;
  status: string;
  reason: string | null;
  merchantReference: string | null;
  provider: string;
  providerReference: string | null;
  providerStatus: string | null;
  failureCode: string | null;
  failureReason: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  completedAtUtc: string | null;
  isSimulatedProvider: boolean;
  idempotency: AdminIdempotencyInfoDto | null;
  events: AdminPaymentEventDto[];
}


export interface UpdateWebhookEndpointRequest {
  url: string;
  subscribedEvents: string[];
}

export interface AdminListWebhookEndpointsQuery {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  merchantId?: string;
  status?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminWebhookEndpointSummaryDto {
  publicId: string;
  merchantPublicId: string;
  merchantName: string;
  url: string;
  status: string;
  subscribedEvents: string[];
  consecutiveFailures: number;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  pausedAtUtc: string | null;
  lastDeliveryStatus: string | null;
  lastDeliveryAtUtc: string | null;
}

export interface AdminListWebhookDeliveriesQuery {
  pageSize?: number;
  cursor?: string | null;
  search?: string;
  status?: string;
  eventType?: string;
  merchantId?: string;
  endpointId?: string;
  fromUtc?: string;
  toUtc?: string;
  sortDirection?: 'asc' | 'desc';
}

export interface AdminWebhookDeliverySummaryDto {
  deliveryId: string;
  eventId: string;
  endpointPublicId: string;
  endpointUrl: string;
  merchantPublicId: string;
  merchantName: string;
  eventType: string;
  status: string;
  attemptCount: number;
  maxAttempts: number;
  lastResponseStatusCode: number | null;
  responseClass: string | null;
  sanitizedError: string | null;
  createdAtUtc: string;
  lastAttemptAtUtc: string | null;
  nextAttemptAtUtc: string | null;
  deliveredAtUtc: string | null;
  canRetry: boolean;
}

export interface AdminWebhookEndpointDetailsDto {
  publicId: string;
  merchantPublicId: string;
  merchantName: string;
  merchantStatus: string;
  url: string;
  status: string;
  subscribedEvents: string[];
  consecutiveFailures: number;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  pausedAtUtc: string | null;
  recentDeliveries: AdminWebhookDeliverySummaryDto[];
}

export interface AdminWebhookDeliveryDetailsDto {
  deliveryId: string;
  eventId: string;
  eventType: string;
  endpointPublicId: string;
  endpointUrl: string;
  endpointStatus: string;
  merchantPublicId: string;
  merchantName: string;
  status: string;
  attemptCount: number;
  maxAttempts: number;
  lastResponseStatusCode: number | null;
  responseClass: string | null;
  sanitizedError: string | null;
  createdAtUtc: string;
  lastAttemptAtUtc: string | null;
  nextAttemptAtUtc: string | null;
  deliveredAtUtc: string | null;
  canRetry: boolean;
  auditHistory: AdminPaymentEventDto[];
}

export interface DashboardCurrencyVolumeDto {
  currency: string;
  paymentCount: number;
  successfulPaymentCount: number;
  capturedMinorUnits: number;
  refundedMinorUnits: number;
}

export interface DashboardCurrencyRefundDto {
  currency: string;
  totalCount: number;
  succeededCount: number;
  pendingCount: number;
  failedCount: number;
  succeededMinorUnits: number;
  pendingMinorUnits: number;
}

export interface AdminDashboardSummaryDto {
  fromUtc: string;
  toUtc: string;
  totalMerchants: number;
  activeMerchants: number;
  newMerchantsInPeriod: number;
  totalPayments: number;
  successfulPayments: number;
  failedPayments: number;
  pendingPayments: number;
  cancelledPayments: number;
  paymentSuccessRate: number | null;
  totalRefunds: number;
  succeededRefunds: number;
  pendingRefunds: number;
  failedRefunds: number;
  cancelledRefunds: number;
  volumeByCurrency: DashboardCurrencyVolumeDto[];
  refundsByCurrency: DashboardCurrencyRefundDto[];
}

export interface DashboardDailyAnalyticsPointDto {
  date: string;
  totalPayments: number;
  successfulPayments: number;
  failedPayments: number;
  pendingPayments: number;
  cancelledPayments: number;
  attemptCount: number;
  attemptSucceededCount: number;
  attemptFailedCount: number;
  refundCount: number;
  succeededRefundCount: number;
  capturedMinorUnits: number;
  refundedMinorUnits: number;
}

export interface DashboardDailyCurrencyPointDto {
  date: string;
  currency: string;
  paymentCount: number;
  successfulPaymentCount: number;
  capturedMinorUnits: number;
  refundCount: number;
  succeededRefundCount: number;
  refundedMinorUnits: number;
}

export interface DashboardStatusCountDto {
  status: string;
  count: number;
}

export interface AdminDashboardAnalyticsDto {
  fromUtc: string;
  toUtc: string;
  selectedCurrency: string | null;
  availableCurrencies: string[];
  dailySeries: DashboardDailyAnalyticsPointDto[];
  dailyCurrencySeries: DashboardDailyCurrencyPointDto[];
  statusDistribution: DashboardStatusCountDto[];
}

export interface RetryWebhookDeliveryResultDto {
  deliveryId: string;
  eventId: string;
  status: string;
  attemptCount: number;
  maxAttempts: number;
  lastResponseStatusCode: number | null;
  responseClass: string | null;
  sanitizedError: string | null;
  lastAttemptAtUtc: string | null;
  nextAttemptAtUtc: string | null;
  deliveredAtUtc: string | null;
}

# API Documentation

Base versioned path: `/api/v1` (except health probes `/health/live`, `/health/ready`). Interactive Swagger UI is enabled in Development (`Swagger:Enabled=true`) and disabled in Staging/Production. Error responses conform to RFC 7807 `application/problem+json` with `correlationId`.

---

## 1. Authentication & Admin Users

| Method | Route | Auth / Policy | Purpose |
|---|---|---|---|
| `POST` | `/api/v1/auth/login` | Anonymous (Rate-limited) | Email + password login; returns full session OR MFA challenge / `admin_mfa_setup` setup token |
| `POST` | `/api/v1/auth/mfa/verify` | Anonymous (`MfaVerify` limit) | Verifies opaque `MfaChallengeToken` with 6-digit TOTP or single-use recovery code; issues full session + cookies |
| `GET` | `/api/v1/auth/mfa/status` | `AdminJwt` | Returns current user's MFA enrollment status and remaining recovery code count (never secrets) |
| `POST` | `/api/v1/auth/mfa/enroll` | `AdminJwt` | Generates pending encrypted TOTP secret, manual key, and `otpauth://` provisioning URI |
| `POST` | `/api/v1/auth/mfa/enroll/confirm` | `AdminJwt` (`MfaVerify` limit) | Confirms initial TOTP code, enables MFA, returns one-time recovery codes, dispatches notification email |
| `POST` | `/api/v1/auth/mfa/recovery-codes/regenerate` | `AdminJwt` (`MfaVerify` limit) | Reauthenticates (password + MFA code), invalidates old codes, issues new one-time recovery codes |
| `POST` | `/api/v1/auth/mfa/disable` | `AdminJwt` (`MfaVerify` limit) | Reauthenticates and disables MFA (blocked when `Mfa:EnforceStrictAccess` requires MFA for role) |
| `POST` | `/api/v1/auth/refresh` | Refresh Cookie + `X-CSRF-Token` | Rotates refresh token atomically; detects token reuse |
| `POST` | `/api/v1/auth/logout` | Cookie + `X-CSRF-Token` / Auth | Revokes refresh token family and clears cookies |
| `GET` | `/api/v1/auth/me` | `AdminJwt` | Returns current authenticated Admin user profile, permissions, and MFA flags |
| `POST` | `/api/v1/auth/change-password` | `AdminJwt` | Verifies current password, updates salted hash, revokes sessions, sends security notification email |
| `POST` | `/api/v1/auth/forgot-password` | Anonymous (Rate-limited) | Issues single-use hashed reset token and dispatches email without account enumeration |
| `POST` | `/api/v1/auth/reset-password` | Anonymous (Rate-limited) | Consumes reset token, updates password, revokes active sessions (preserves MFA), notifies user |
| `POST` | `/api/v1/admin/users/bootstrap` | `AdminProvisioning` (`X-Admin-Key`) | Creates initial `SuperAdmin` when none exist; permanently locks afterward |
| `GET` | `/api/v1/admin/users` | `AdminSuperAdmin` | Lists Admin accounts with `MfaEnabled` flag (no hashes/salts/MFA secrets returned) |
| `POST` | `/api/v1/admin/users` | `AdminSuperAdmin` | Creates Admin account (`SuperAdmin`, `Admin`, `Support`, `ReadOnly`) |
| `PUT` | `/api/v1/admin/users/{id}/role` | `AdminSuperAdmin` | Updates target Admin user's role |
| `POST` | `/api/v1/admin/users/{id}/activate` | `AdminSuperAdmin` | Activates an Admin account |
| `POST` | `/api/v1/admin/users/{id}/deactivate` | `AdminSuperAdmin` | Deactivates an Admin account and revokes all refresh tokens |
| `POST` | `/api/v1/admin/users/{id}/mfa/reset` | `AdminSuperAdmin` | Reauthenticated SuperAdmin recovery reset clearing target MFA secret/recovery codes & revoking sessions |

---

## 2. Merchant-Facing APIs (`MerchantApiKey` Bearer)

- **Identity:** `GET /api/v1/merchant/me`, `GET /api/v1/merchant/credentials`, `GET /api/v1/merchant/tenants/{merchantPublicId}` (`Scope:payments:read`)
- **Payments:** `POST /api/v1/payments` (`payments:write`, `Idempotency-Key`), `POST /api/v1/payments/{id}/verify` (`payments:write`, `Idempotency-Key`, verifies Razorpay checkout HMAC + authoritative provider payment state), `POST /api/v1/payments/{id}/authorize`, `POST /api/v1/payments/{id}/capture`, `POST /api/v1/payments/{id}/cancel`, `GET /api/v1/payments`, `GET /api/v1/payments/{id}`
- **Refunds:** `POST /api/v1/payments/{paymentId}/refunds` (`refunds:write`, `Idempotency-Key`), `GET /api/v1/payments/{paymentId}/refunds` (`refunds:read`)
- **Webhooks (Tenant-Scoped):** `POST /api/v1/webhooks/endpoints` (`webhooks:write`), `GET /api/v1/webhooks/endpoints`, `PUT /api/v1/webhooks/endpoints/{id}`, `POST /api/v1/webhooks/endpoints/{id}/rotate-secret`, `POST /api/v1/webhooks/endpoints/{id}/activate|deactivate`, `GET /api/v1/webhooks/deliveries`, `POST /api/v1/webhooks/deliveries/{id}/retry`

---

## 3. Provider Inbound Webhooks

- `POST /api/v1/webhooks/{provider}` — Anonymous endpoint verified exclusively via provider cryptographic signature (`X-Mock-Signature` for mock provider; raw-body HMAC-SHA256 `X-Razorpay-Signature` + `X-Razorpay-Event-Id` for Razorpay), replay tolerance window, 256 KiB payload limit, and `(Provider, ProviderEventId)` inbox deduplication.

---

## 4. Administrative Operations (`AdminJwt` or Dev/Testing `AdminProvisioning`)

- **Merchants (`AdminRead` / `AdminWrite`):** `GET /api/v1/admin/merchants`, `GET /api/v1/admin/merchants/{id}`, `POST /api/v1/admin/merchants`, `PUT /api/v1/admin/merchants/{id}`, `POST /api/v1/admin/merchants/{id}/activate|deactivate`
- **Dashboard Analytics (`AdminRead`):** `GET /api/v1/admin/dashboard/summary` (server-side cross-merchant totals, per-currency captured & refunded amounts, inclusive UTC `[fromUtc, toUtc]` date filtering), `GET /api/v1/admin/dashboard/analytics` (UTC daily payment/attempt/refund trends, per-currency daily series, status distribution, optional `?currency=`)
- **API Credentials (`AdminRead` / `AdminWrite`):** `GET /api/v1/admin/api-credentials`, `GET /api/v1/admin/api-credentials/{id}`, `POST /api/v1/admin/merchants/{id}/credentials`, `POST /api/v1/admin/api-credentials/{id}/revoke`, `POST /api/v1/admin/api-credentials/{id}/rotate` (legacy `credentials/{id}/*` aliases preserved)
- **Payments & Transactions (`AdminRead`):** `GET /api/v1/admin/payments`, `GET /api/v1/admin/payments/{paymentId}`, `GET /api/v1/admin/transactions`
- **Refunds (`AdminRead` / `AdminWrite`):** `GET /api/v1/admin/refunds`, `GET /api/v1/admin/refunds/{id}`, `POST /api/v1/admin/payments/{paymentId}/refunds`
- **Webhooks (`AdminRead` / `AdminWrite` / `AdminSupport`):** `GET /api/v1/admin/webhooks/endpoints`, `GET /api/v1/admin/webhooks/endpoints/{id}`, `PUT /api/v1/admin/webhooks/endpoints/{id}`, `POST /api/v1/admin/webhooks/endpoints/{id}/activate|deactivate`, `GET /api/v1/admin/webhooks/deliveries`, `GET /api/v1/admin/webhooks/deliveries/{id}`, `POST /api/v1/admin/webhooks/deliveries/{id}/retry`
- **Monitoring & Observability (`AdminRead`):** `GET /api/v1/admin/audit-logs`, `GET /api/v1/admin/audit-logs/{id}`, `GET /api/v1/admin/outbox`, `GET /api/v1/admin/outbox/{id}`, `GET /api/v1/admin/reconciliation`, `GET /api/v1/admin/reconciliation/{id}`, `GET /api/v1/admin/workers/health`, `GET /api/v1/admin/observability/summary`, `GET /api/v1/admin/observability/health`, `GET /api/v1/admin/observability/logs`
- **System Health (Anonymous):** `GET /health/live`, `GET /health/ready`, `GET /api/v1/system/info`

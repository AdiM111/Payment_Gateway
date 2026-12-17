# Phase 7.24 — Enterprise Compliance & Governance Policy

## 1. Regulatory Scope & Architecture Boundaries
The Payment Gateway acts strictly as an orchestration control plane coordinating payment intents, idempotency, webhooks, refunds, and merchant notifications with external Payment Service Providers (PSPs).

- **No Raw Cardholder Data:** Storing, transmitting, or processing raw PANs (Primary Account Numbers), CVV/CVC, expiry dates, or track data is prohibited. Card entry is delegated to hosted PSP checkout/tokenization (`RazorpayCheckoutModal` / Razorpay Checkout SDK).
- **Automated Enforcement:** Both `CreatePaymentRequestValidator` and `CreateRefundRequestValidator` reject metadata keys including `pan`, `card`, `cardnumber`, `card_number`, `cvv`, `cvc`, `cvv2`, `cid`, `expiry`, and `trackdata` with HTTP `400 Bad Request`.
- **Log & Diagnostics Redaction:** `SensitiveDataDestructuringPolicy` and `DiagnosticSanitizer` scrub passwords, JWTs, API keys (`pg_*`), SendGrid keys (`SG.*`), Razorpay keys (`rzp_test_*`/`rzp_live_*`), webhook secrets, MFA secrets/recovery codes, encryption keys, and card digit patterns from logs and diagnostics.
- **No Unverified Compliance Claims:** This codebase implements security, segregation, auditability, and data-minimization engineering controls aligned with FinTech best practices; formal PCI DSS, SOC 2, or GDPR certification depends on hosting infrastructure, provider agreements, operational processes, and qualified third-party assessment prior to any production launch.

---

## 2. Cryptographic Key Management & Secrets Governance
- **Admin Passwords:** PBKDF2-HMAC-SHA512 (`310,000` iterations, 32-byte CSPRNG salt per user, constant-time `FixedTimeEquals`).
- **Merchant API Keys:** Salted + server-peppered PBKDF2-HMAC-SHA512 (`100,000` iterations) with non-secret `pg_test_` / `pg_live_` lookup prefixes. Live SQL projections verify revocation, expiry, and merchant status immediately on every request.
- **TOTP MFA Secrets & Recovery Codes:** AES-256-GCM encryption at rest (`Security:MfaEncryptionKey`) for TOTP secrets, replay-step enforcement (`LastUsedTotpTimeStep`), and SHA-256 hashed single-use recovery codes.
- **Outbound Webhook Signing Secrets:** AES-256-GCM encryption at rest (`Security:WebhookSecretEncryptionKey`) with `RotationGraceHours` overlap support.
- **Session Cookies & Browser Storage:** Refresh tokens (`HttpOnly`, `SameSite=Strict`, `Secure` enforced in Production) paired with double-submit `X-CSRF-Token` validation; zero auth tokens stored in `localStorage`/`sessionStorage`.
- **Source Control Hygiene:** Verified via CI (`security-audit.yml`) and `scripts/verify-local-readiness.ps1`; secrets are injected exclusively via `.NET User Secrets` (Development) or untracked `.env.staging` / secure environment variables.

---

## 3. Data Classification & Retention Matrix

| Data Store / Table | Classification | Protection Mechanism | Retention / Lifecycle Policy |
|---|---|---|---|
| `Payments`, `PaymentAttempts`, `Refunds` | Tier 1 Financial Record | `bigint` minor units + ISO 4217 exponents; tenant isolation (`MerchantId`); `RowVersion` / `UPDLOCK` | Retained per financial ledger/accounting policy; protected via SQL Server FULL backup chain (`DISASTER_RECOVERY.md`) |
| `IdempotencyRecords` | Tier 1 Consistency | Scoped `(MerchantId, KeyHash)` unique index; SHA-256 canonical request hash | TTL (`Idempotency:RetentionHours = 24`); expired entries pruned cleanly via batched `PruneExpiredAsync` |
| `AuditEntries` | Compliance Audit Trail | Append-only DB writes with actor, action, resource ID, correlation ID, sanitized metadata | Immutable operational record; never exposes raw credentials |
| `AdminUsers`, `ApiCredentials`, `RefreshTokens`, `PasswordResetTokens`, `AdminRecoveryCodes`, `MfaChallenges` | High-Sensitivity Auth | Salted PBKDF2 / SHA-256 hashes + AES-256-GCM TOTP secrets | Expired tokens/challenges rejected immediately; revoked API keys invalidated synchronously |
| `OutboxMessages`, `WebhookDeliveries`, `ProviderEvents` | Operational Eventing | Unique `(Provider, ProviderEventId)` inbox; SSRF-safe signed HTTPS egress | Bounded retry limits + Dead-letter tracking |
| `DatabaseBackupRecords` | Disaster Recovery | Native SQL `CHECKSUM` + `RESTORE VERIFYONLY`; zero credential logging | Retention governed by `DatabaseBackup:RetentionDays` & `MinimumRetainedFullBackups` |

---

## 4. Access Governance & Financial Controls
- **RBAC Boundaries:** `SuperAdmin`, `Admin`, `Support`, `ReadOnly` Admin roles plus scoped Merchant API tokens (`payments:*`, `refunds:*`, `webhooks:*`). Read-only Admin console sessions cannot execute merchant payment/refund mutations except privileged administrative actions authorized by policy.
- **Cross-Entity Ledger Verification:** On-demand `GET /api/v1/admin/financial-controls/integrity` (`IFinancialControlsService`) verifies `AmountMinorUnits > 0`, `0 <= CapturedMinorUnits <= AmountMinorUnits`, `0 <= RefundedMinorUnits <= CapturedMinorUnits`, `Payments.RefundedMinorUnits == SUM(Succeeded Refunds)`, and status-balance consistency across every currency.

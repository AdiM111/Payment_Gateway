# Transactional Email Integration Guide (Phase 7.14)

## 1. Provider-Independent Architecture

The Payment Gateway decouples password reset and security notification emails from any single email provider:

- **`IEmailSender` (`src/PaymentGateway.Application/Interfaces/IEmailServices.cs`):** Provider transport contract returning `EmailSendResult` (`Succeeded`, `Provider`, `ProviderMessageId`, `IsTransientFailure`, `ErrorSummary`).
- **`SendGridEmailSender` (`src/PaymentGateway.Infrastructure/Notifications/EmailSenders.cs`):** SendGrid v3 Mail Send REST API adapter (`POST mail/send` via named `HttpClient` `"SendGridEmailClient"`), enforcing configurable timeouts (`Email:TimeoutSeconds`), Bearer authentication using `Email:SendGrid:ApiKey`, and HTTP status classification (`429`/`5xx` as transient, `4xx` as permanent).
- **`DevelopmentEmailSender`:** Non-production `DevelopmentLog` adapter recording simulated delivery IDs without printing email bodies, reset URLs, tokens, or secrets into logs.
- **`ITransactionalEmailTemplateService` (`TransactionalEmailTemplateService`):** Generates responsive HTML (with `WebUtility.HtmlEncode`) paired with plain-text equivalents across 5 templates:
  1. `PasswordReset` (`BuildPasswordResetEmail`)
  2. `EmailVerification` (`BuildEmailVerificationEmail`)
  3. `AdminSecurityNotification` (`BuildSecurityNotificationEmail`)
  4. `MfaEnrollment` (`BuildMfaEnrollmentNotificationEmail`)
  5. `MfaSecurityChange` (`BuildMfaSecurityChangeEmail`)

---

## 2. Password Reset & Security Event Tracking

- **Reset Flow (`AdminAuthService`):**
  1. `POST /api/v1/auth/forgot-password` returns a generic HTTP `200 OK` message regardless of email existence or active state (no user enumeration).
  2. Generates a 32-byte CSPRNG token and persists only its SHA-256 hex digest (`PasswordResetTokens.TokenHash`), invalidating prior unused reset tokens for that user.
  3. Configurable short expiration via `Email:PasswordResetTokenExpiryMinutes` (`5`–`120` minutes, default `30` in Development / `20` in Production).
  4. Single-use reset tokens are marked used atomically upon `POST /api/v1/auth/reset-password`, which revokes all active `RefreshTokens` (`RevocationReason = "password_reset"`), audits the completion, and dispatches an `AdminSecurityNotification`.
- **Delivery Persistence (`EmailDeliveryRecords`):**
  - `TransactionalEmailDeliveryService` retries transient failures with jittered backoff up to `Email:MaxRetries` (capped at `3`), stores `RecipientEmail`, `TemplateName`, `Subject`, `Provider`, `Status` (`Pending` / `Sent` / `Failed`), `AttemptCount`, `ProviderMessageId`, and sanitized error messages (`DiagnosticSanitizer.SanitizeText`) alongside an `AuditEntry` (`email.dispatched` or `email.delivery_failed`).
  - Never stores raw reset tokens or email API keys in SQL Server or logs.

---

## 3. Configuration & Validation (`EmailConfigValidator`)

Configure via environment variables or secret manager (`appsettings*.json` contains non-secret defaults only):

- `Email:Provider`: `"DevelopmentLog"` or `"SendGrid"` (`Production` & `Staging` default to `"SendGrid"`).
- `Email:SenderEmail` / `Email:SenderName`
- `Email:PublicBaseUrl`: Valid `https://` origin outside Development/Testing (used to construct password reset and verification links cleanly).
- `Email:SendGrid:ApiKey` & `Email:SendGrid:BaseUrl` (`https://api.sendgrid.com/v3/`)
- `ProductionConfigValidator` blocks startup outside `Development`/`Testing` when `SendGrid` is active without a valid `SenderEmail`, HTTPS `PublicBaseUrl`, or `SendGrid:ApiKey`.

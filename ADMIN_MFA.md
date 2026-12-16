# Admin Multi-Factor Authentication (MFA) Guide (Phase 7.14)

## 1. Standards & Cryptographic Design

- **TOTP Algorithm (`Rfc6238TotpService`):** RFC 6238 / RFC 4226 / RFC 4648 HMAC-SHA1 TOTP with 6-digit codes, 30-second time steps, CSPRNG 160-bit Base32 secrets, constant-time code comparison (`CryptographicOperations.FixedTimeEquals`), and bounded drift tolerance (`Mfa:AllowedDriftSteps`, clamped `0`–`2`).
- **Encryption at Rest (`MfaSecretProtector`):** Encrypts `EncryptedMfaSecret` and `PendingEncryptedMfaSecret` in `AdminUsers` using AES-256-GCM (`v1:{base64(nonce + ciphertext + tag)}`) with key resolution `Security:MfaEncryptionKey` -> `Mfa:MfaEncryptionKey` -> `Security:WebhookSecretEncryptionKey` (Production/Staging fails closed if missing; Development/Testing falls back cleanly).
- **Replay Protection:** `AdminUser.LastUsedTotpTimeStep` records the last accepted 30-second step (`TryRecordTotpTimeStep`), blocking reuse of any TOTP code within the same or earlier time step.
- **Single-Use Recovery Codes (`AdminRecoveryCodes`):** Generates ambiguous-character-free `XXXX-XXXX-XXXX` codes (default count `Mfa:RecoveryCodeCount = 10`). Only SHA-256 hashes are persisted; raw codes are returned once on enrollment confirm or explicit regeneration.

---

## 2. Authentication & Enrollment Flows

1. **Enrollment (`GET /api/v1/auth/mfa/status`, `POST /api/v1/auth/mfa/enroll`, `POST /api/v1/auth/mfa/enroll/confirm`):**
   - `BeginEnrollmentAsync` stores only `PendingEncryptedMfaSecret` and `PendingMfaExpiresAtUtc`; `MfaEnabled` remains `false` until a valid TOTP code confirms device possession.
   - `PaymentGateway.Frontend` renders QR codes strictly locally in browser memory using the `qrcode` library (`QRCode.toDataURL` in `MfaManagementPage.tsx`) without sending secrets to third-party image APIs, and clears pending secrets/recovery codes from component state on unmount.
2. **MFA Login Challenge (`POST /api/v1/auth/login` -> `POST /api/v1/auth/mfa/verify`):**
   - When `MfaEnabled == true`, password login returns `RequiresMfa: true` with a short-lived opaque `MfaChallengeToken` (stored hashed in `MfaChallenges` with `MaxChallengeFailedAttempts` lockout tracking) and issues **no** access JWT or refresh cookie.
   - Rate-limited via `RateLimitPolicies.MfaVerify` (`RateLimiting:MfaVerify`).
   - Submitting a valid 6-digit TOTP code or unused recovery code completes login and issues the normal `admin_access` JWT + `HttpOnly` refresh cookie + CSRF cookie.
   - Password reset does **not** disable or bypass enrolled MFA.
3. **Strict Role Enforcement (`Mfa:EnforceStrictAccess`):**
   - Configured `true` in `appsettings.Staging.json` and `appsettings.Production.json` (`RequiredRoles`: `SuperAdmin`, `Admin`).
   - Required roles signing in without MFA receive `MfaEnrollmentRequired: true` and a restricted setup JWT (`token_type = "admin_mfa_setup"`, no refresh token).
   - Backend authorization policies (`AdminSuperAdmin`, `AdminWrite`, `AdminOnly`, `AdminSupport`, `AdminRead`) reject `admin_mfa_setup` tokens with HTTP `403 Forbidden`, permitting only `/api/v1/auth/me`, `/api/v1/auth/logout`, `/api/v1/auth/change-password`, and `/api/v1/auth/mfa/*` until enrollment completes.
   - Required roles under `EnforceStrictAccess` cannot self-disable MFA cleanly (`mfa_disable_blocked_by_policy`), preventing policy bypass.

---

## 3. Recovery Code Management & SuperAdmin Recovery Reset

- **Self-Service Regeneration & Disable (`POST /api/v1/auth/mfa/recovery-codes/regenerate`, `POST /api/v1/auth/mfa/disable`):** Requires reauthentication with current password plus an active TOTP code or unused recovery code. Regeneration revokes all prior unused recovery codes immediately.
- **SuperAdmin Recovery Reset (`POST /api/v1/admin/users/{id}/mfa/reset`):** Authorized `SuperAdmin` accounts can reset another administrator's MFA credentials after reauthenticating (`CurrentPassword` + SuperAdmin's TOTP code when SuperAdmin MFA is active). Clears `EncryptedMfaSecret`, marks all recovery codes used, consumes open `MfaChallenges`, revokes all active `RefreshTokens`, records an `AuditEntry`, and dispatches an `MfaSecurityChange` email notification.

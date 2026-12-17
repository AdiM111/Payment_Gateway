# Database Documentation (SQL Server + EF Core 10)

## 1. Entities & Core Tables

| Table | Primary Key | Unique Constraints / Indexes | Concurrency / Checks |
|---|---|---|---|
| `Merchants` | `Id` (`uniqueidentifier`) | `UX_Merchants_PublicId`, `UX_Merchants_Name` | `RowVersion`, `Status` string conversion, currency & domain checks |
| `ApiCredentials` | `Id` | `UX_ApiCredentials_PublicId`, `UX_ApiCredentials_KeyPrefix`, `(MerchantId, RevokedAtUtc)` | Stores only `KeyPrefix` + PBKDF2-SHA512 `KeyHash` |
| `Payments` | `Id` | `UX_Payments_PublicId`, `UX_Payments_MerchantId_MerchantReference` (filtered), `(MerchantId, Status, CreatedAtUtc)`, `IX_Payments_CreatedAtUtc_Status` | `RowVersion`, `AmountMinorUnits > 0`, `Captured <= Amount`, `Refunded <= Captured` |
| `PaymentAttempts` | `Id` | `UX_PaymentAttempts_PublicId`, `(PaymentId, AttemptNumber)`, `(Provider, ProviderReference)`, `IX_PaymentAttempts_StartedAtUtc_Status` | Positive attempt number check |
| `Refunds` | `Id` | `UX_Refunds_PublicId`, `UX_Refunds_PaymentId_IdempotencyKey`, `(PaymentId, Status)`, `IX_Refunds_CreatedAtUtc_Status` | `RowVersion`, `AmountMinorUnits > 0` |
| `IdempotencyRecords` | `Id` | `UX_IdempotencyRecords_MerchantId_KeyHash`, `(ExpiresAtUtc)` | Prevents concurrent duplicate charges/refunds |
| `ProviderEvents` | `Id` | `UX_ProviderEvents_Provider_ProviderEventId`, `(Outcome, ReceivedAtUtc)` | Provider-level webhook deduplication |
| `MerchantWebhookEndpoints` | `Id` | `UX_MerchantWebhookEndpoints_PublicId`, `(MerchantId, Status)` | `RowVersion` |
| `WebhookDeliveries` | `Id` | `UX_WebhookDeliveries_OutboxMessageId_MerchantWebhookEndpointId`, `(Status, NextAttemptAtUtc)` | Bounded `RetryCount`, SSRF-checked delivery |
| `OutboxMessages` | `Id` | `(Status, NextAttemptAtUtc, CreatedAtUtc)`, `(AggregateType, AggregateId)` | `RetryCount >= 0`, `UPDLOCK, READPAST` lease claiming |
| `AuditEntries` | `Id` | `(MerchantId, TimestampUtc)`, `(ResourceType, ResourceId)`, `(TimestampUtc)` | Append-only operational/security audit log |
| `ManagedWebhookSecrets` | `Id` | `UX_ManagedWebhookSecrets_SecretReference` | AES-256-GCM encrypted webhook signing secrets |
| `WorkerHeartbeats` | `WorkerName` | PK `WorkerName` | Cross-process execution telemetry |
| `AdminUsers` | `Id` | `UX_AdminUsers_NormalizedEmail` | Unique per-user `PasswordSalt` + PBKDF2 `PasswordHash` |
| `RefreshTokens` | `Id` | `UX_RefreshTokens_TokenHash`, `(UserId, RevokedAtUtc)`, `TokenFamilyId` | SHA-256 `TokenHash`, single-use `ReplacedByTokenId` |
| `PasswordResetTokens` | `Id` | `UX_PasswordResetTokens_TokenHash`, `(UserId, UsedAtUtc)` | Short-lived single-use hashed token |

## 2. Migration History

1. `InitialPaymentGatewaySchema` (Phase 2)
2. `Phase3MerchantUniqueNameConstraint`
3. `Phase4PaymentMetadataAndIndexes`
4. `Phase5RefundMetadataAndColumns`
5. `Phase6WebhooksOutboxAndSecrets`
6. `Phase79WorkerHeartbeats`
7. `Phase710AdminAuthAndRefreshTokens`
8. `Phase720DashboardAggregationIndexes` (adds cross-merchant UTC range indexes `IX_Payments_CreatedAtUtc_Status`, `IX_Refunds_CreatedAtUtc_Status`, `IX_PaymentAttempts_StartedAtUtc_Status`)
9. `Phase720ObservabilityWorkerTelemetry` (adds `SuccessfulCycleCount`, `LastCycleDurationMs`, `TotalDurationMs` onto `WorkerHeartbeats`)

All migrations are **additive**. Auto-migration on API startup is intentionally **disabled**.

## 3. Connection Resiliency & Backup / Restore Procedures

- `PaymentGatewayDbContext` enables SQL Server `EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: 5s)` and `CommandTimeout(15s)`.
- **Backup (Production/Staging):** Enable automated Full daily + Differential (6h) + Transaction Log (5–15m) backups in SQL Server / Azure SQL with point-in-time recovery (PITR) and off-site geo-redundant storage.
- **Pre-Migration Backup Command (SQL Server example):**
  ```sql
  BACKUP DATABASE [PaymentGatewayDb_Prod]
  TO DISK = N'/var/opt/mssql/backup/PaymentGatewayDb_PreDeploy.bak'
  WITH CHECKSUM, COMPRESSION, STATS = 10;
  ```
- **Idempotent Roll-Forward Script Inspection:**
  ```powershell
  dotnet ef migrations script --idempotent --project src/PaymentGateway.Infrastructure --startup-project src/PaymentGateway.API --output artifacts/migration.sql
  ```
- **Restore & Verify:** Restore into an isolated staging/recovery database (`WITH RECOVERY`), run `RESTORE VERIFYONLY`, and validate row counts/migrations history (`__EFMigrationsHistory`) before cutting traffic back.
- **Complete Backup & DR Runbook:** See [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md) and helper scripts [backup-database.ps1](scripts/backup-database.ps1) and [restore-database.ps1](scripts/restore-database.ps1) (tracked via `DatabaseBackupRecords` and `IDatabaseBackupService`).

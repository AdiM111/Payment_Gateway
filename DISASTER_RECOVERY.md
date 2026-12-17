# Database Backup & Disaster Recovery Runbook (SQL Server 2022)

## 1. Audited Local SQL Server Baseline
- **SQL Server Instance:** `localhost` — `SQL Server 2022 Developer Edition (64-bit)` (`16.0.1230.4`)
- **Primary Development Database:** `PaymentGatewayDb_Dev`
- **Recovery Model:** `FULL` (`compatibility_level = 160`, `state = ONLINE`)
- **Default Instance Backup Directory:** `InstanceDefaultBackupPath` (`C:\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER\MSSQL\Backup` on local host; resolved dynamically at runtime when `DatabaseBackup:BackupDirectory` is left empty)
- **Compression Support:** Supported on Developer/Standard/Enterprise editions; automatically bypassed if deployed on SQL Server Express Edition.

> **Important:** `DatabaseBackup:EnableScheduledBackups` is `false` by default in `appsettings*.json` so automated background scheduling does not run unrequested during local dev/tests. Recommended schedules below apply when enabled (`EnableScheduledBackups: true`) or executed via OS Task Scheduler.

---

## 2. Critical Data & Recovery Priority Classification

| Priority | Tables | Financial / Security Role |
|---|---|---|
| **Tier 1 — Authoritative Ledger & Idempotency** | `Payments`, `PaymentAttempts`, `Refunds`, `IdempotencyRecords` | Core money states, minor-unit captured/refunded balances, duplicate-charge prevention |
| **Tier 2 — Tenants, Auth & Secrets** | `Merchants`, `ApiCredentials`, `AdminUsers`, `RefreshTokens`, `PasswordResetTokens`, `AdminRecoveryCodes`, `MfaChallenges`, `ManagedWebhookSecrets`, `MerchantWebhookEndpoints` | Merchant tenants, hashed API credentials, MFA TOTP secrets, encrypted signing keys |
| **Tier 3 — Eventing, Webhooks & Audit** | `OutboxMessages`, `WebhookDeliveries`, `ProviderEvents`, `AuditEntries`, `DatabaseBackupRecords`, `EmailDeliveryRecords`, `WorkerHeartbeats` | Reliable event fan-out, provider webhook inbox deduplication, immutable audit log, backup history |

---

## 3. Backup Strategy & Recovery Model Rules

### Recovery Model Impact (`FULL` vs `SIMPLE`)
- `PaymentGatewayDb_Dev` runs in **`FULL`** recovery model, which enables **Full**, **Differential**, and **Transaction Log** backups (supporting Point-In-Time Recovery / `STOPAT` to a second).
- Because the database uses `FULL` recovery, the `.ldf` transaction log grows until a **Transaction Log backup (`BACKUP LOG`)** runs (or full-log pressure hits). Never switch a production/staging financial database to `SIMPLE` without accepting loss of point-in-time recovery.
- `SqlServerDatabaseBackupService` and `scripts/backup-database.ps1` **never alter the database recovery model automatically**. If a database uses `SIMPLE` recovery, `TransactionLog` backup requests are rejected cleanly with `log_backup_requires_full_recovery`.

### Backup Chain & Recommended Schedule

| Backup Type | File Extension | Recommended Schedule (When Enabled) | Target RPO / Purpose |
|---|---|---|---|
| **Full** | `*.bak` | Daily (`ScheduledFullIntervalHours = 24`) & before every schema migration | Base snapshot for all differentials and log chains |
| **Differential** | `*.dif` | Every 6 hours (`ScheduledDifferentialIntervalHours = 6`) | Fast recovery by applying only extents changed since last Full |
| **Transaction Log** | `*.trn` | Every 15 minutes (`ScheduledLogIntervalMinutes = 15`) | Point-in-time recovery (`STOPAT`) + log truncation |

### Concurrency, Security & Retention
- **Exclusive Locking:** `SqlServerDatabaseBackupService` acquires SQL Server `sp_getapplock` (`Exclusive`, timeout `0`) per database to prevent concurrent backup collisions (`409 backup_in_progress`).
- **Unique Timestamped Naming:** `{Database}_{BackupType}_{yyyyMMddTHHmmssfffZ}_{ShortGuid}.{bak|dif|trn}` — never overwrites prior backup files.
- **Verification:** Runs native `WITH CHECKSUM` + `RESTORE VERIFYONLY ... WITH CHECKSUM` after backup (`VerifyAfterBackup = true`) and logs execution metadata into `DatabaseBackupRecords` + `AuditEntries` without ever logging connection strings or credentials.
- **Chain-Safe Retention (`PruneExpiredBackupsAsync`):** Keeps at least `MinimumRetainedFullBackups` (default `2`) complete Full backups plus all Differential/Log backups newer than the earliest retained Full backup, deleting only older expired backups beyond `RetentionDays`.
- **Source Control Safety:** `.gitignore` ignores `*.bak`, `*.dif`, `*.trn`, and `backups/`. Do not store connection strings or backups inside Git.

---

## 4. Operational Procedures

### A. Execute Local Backups (PowerShell CLI)
```powershell
# 1. Full database backup + RESTORE VERIFYONLY checksum check
.\scripts\backup-database.ps1 -BackupType Full

# 2. Differential backup (requires at least one prior Full backup)
.\scripts\backup-database.ps1 -BackupType Differential

# 3. Transaction log backup (requires FULL or BULK_LOGGED recovery model)
.\scripts\backup-database.ps1 -BackupType TransactionLog
```

### B. Privileged API Endpoints (`PaymentGateway.API`)
- `GET /api/v1/admin/backups/capabilities` (`AdminRead`): Inspects SQL Server edition, recovery model, compression support, backup directory, DB file sizes, and latest backup timestamps.
- `GET /api/v1/admin/backups/history` (`AdminRead`): Cursor-paginated `DatabaseBackupRecords` audit trail.
- `POST /api/v1/admin/backups` (`SuperAdmin` only): Executes Full, Differential, or TransactionLog backup with checksum verification.
- `POST /api/v1/admin/backups/prune` (`SuperAdmin` only): Runs chain-safe retention pruning.

### C. Safe Isolated Recovery Verification (Recommended DR Drill)
Restores Full -> Differential -> Transaction Log chain into an **isolated temporary database**, executes `DBCC CHECKDB WITH NO_INFOMSGS`, checks `__EFMigrationsHistory`, and drops ONLY the temporary database:
```powershell
.\scripts\restore-database.ps1 `
  -FullBackupPath "C:\Path\To\PaymentGatewayDb_Dev_Full_....bak" `
  -DifferentialBackupPath "C:\Path\To\PaymentGatewayDb_Dev_Differential_....dif" `
  -LogBackupPaths @("C:\Path\To\PaymentGatewayDb_Dev_TransactionLog_....trn") `
  -TestRestoreOnly
```

### D. Full Target Database Restoration Sequence (Emergency Recovery)
1. Stop `PaymentGateway.API` and `PaymentGateway.Worker` so active pools close cleanly.
2. Back up the tail of the active log (if the `.mdf` is inaccessible/corrupted or online):
   `BACKUP LOG [PaymentGatewayDb] TO DISK = N'...' WITH NORECOVERY, NO_TRUNCATE;`
3. Restore the latest valid **Full** backup `WITH CHECKSUM, REPLACE, NORECOVERY`.
4. Restore the latest **Differential** backup (if any) `WITH CHECKSUM, NORECOVERY`.
5. Restore every **Transaction Log** backup created *after* that Differential (or Full if no Differential) in strict chronological LSN order with `NORECOVERY`, finishing the last log with `RECOVERY` (and optional `STOPAT = '<UTC timestamp>'`).
6. Run `DBCC CHECKDB ([PaymentGatewayDb]) WITH NO_INFOMSGS;` and switch `SET MULTI_USER`.
7. Start `PaymentGateway.Worker` and `PaymentGateway.API`, verify `/health/ready`, and allow `ReconciliationWorker` to reconcile any in-flight `Processing` payments/refunds from the PSP.

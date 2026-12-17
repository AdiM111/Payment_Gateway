# Phase 7.28 — Final Project Handover Runbook

## 1. Platform Summary & Local Architecture
The Payment Gateway is a modular-monolith **Clean Architecture** orchestration platform built with **.NET 10 / ASP.NET Core 10**, **Entity Framework Core 10 + SQL Server 2022**, **.NET Background Workers**, and a **React 19 + TypeScript + Vite** Admin Console.

| Layer / Component | Location | Responsibility |
|---|---|---|
| **Domain** | [`src/PaymentGateway.Domain`](src/PaymentGateway.Domain) | Entities (`Merchant`, `Payment`, `PaymentAttempt`, `Refund`, `ApiCredential`, `IdempotencyRecord`, `OutboxMessage`, `ProviderEvent`, `WebhookDelivery`, `AuditEntry`, `AdminUser`, `DatabaseBackupRecord`), minor-unit `Money`/`Currency` (`0`/`2`/`3` decimals), lifecycle rules |
| **Application** | [`src/PaymentGateway.Application`](src/PaymentGateway.Application) | Service interfaces, DTO contracts, FluentValidation (including PAN/CVV metadata blocking) |
| **Infrastructure** | [`src/PaymentGateway.Infrastructure`](src/PaymentGateway.Infrastructure) | SQL Server EF Core 10 persistence + 14 migrations, PBKDF2/AES-256-GCM cryptography, `ApiCredentialVerificationCache`, `MockPaymentProvider`, `RazorpayPaymentProvider` (Sandbox), `SendGrid`/`DevelopmentEmailSender`, `OutboxProcessor`, `WebhookDeliveryProcessor`, `ReconciliationProcessor`, `SqlServerDatabaseBackupService`, `SqlServerFinancialControlsService` |
| **API** | [`src/PaymentGateway.API`](src/PaymentGateway.API) | HTTP v1 endpoints, JWT/Cookie/CSRF/Merchant API Key auth, RBAC, `ProductionConfigValidator`, `--migrate-only` mode, Serilog + OpenTelemetry correlation, `/health/live`, `/health/ready`, `/api/v1/admin/financial-controls/integrity` |
| **Worker** | [`src/PaymentGateway.Worker`](src/PaymentGateway.Worker) | Autonomous background host running Outbox dispatch, SSRF-safe signed webhook delivery, reconciliation, worker heartbeats, and opt-in backup scheduler |
| **Frontend** | [`PaymentGateway.Frontend`](PaymentGateway.Frontend) | Memory-only JWT/CSRF AuthContext, lazy-loaded routes, Recharts analytics, Merchant/Payment/Refund/Webhook/Credential/Monitoring/MFA Admin console |
| **Performance** | [`perf/PaymentGateway.PerformanceTests`](perf/PaymentGateway.PerformanceTests) | Local NBomber load/stress/spike/endurance/recovery harness & worker benchmarks against ephemeral SQL DB |
| **Operations Scripts** | [`scripts/`](scripts) | `verify-local-readiness.ps1`, `backup-database.ps1`, `restore-database.ps1`, `start-local-staging.ps1`, `verify-coverage.mjs` |

---

## 2. Local Operator Commands (Non-Docker Development & Local Staging)

### A. Preflight Readiness Check
```powershell
.\scripts\verify-local-readiness.ps1
```

### B. Apply Database Migrations
```powershell
dotnet run --project src/PaymentGateway.API -- --migrate-only
```

### C. Run Locally (Development)
1. Configure local secrets via `.NET User Secrets` (never commit secrets):
   - See [ENVIRONMENT_VARIABLES.md](ENVIRONMENT_VARIABLES.md) and [ADMIN_MFA.md](ADMIN_MFA.md).
2. Start backend API, Worker, and Frontend in separate terminals:
```powershell
dotnet run --project src/PaymentGateway.API --launch-profile http
$env:DOTNET_ENVIRONMENT = "Development"; dotnet run --project src/PaymentGateway.Worker
npm --prefix PaymentGateway.Frontend run dev
```
- API: `http://localhost:5085` (`http://localhost:5085/swagger` in Development)
- Frontend Admin Console: `http://localhost:5173`

### D. Database Backup & Recovery Drill
```powershell
.\scripts\backup-database.ps1 -BackupType Full
.\scripts\restore-database.ps1 -FullBackupPath "<path>.bak" -TestRestoreOnly
```

### E. Execute Full Test & Performance Verification
```powershell
dotnet test PaymentGateway.sln -m:1 --no-restore
npm --prefix PaymentGateway.Frontend test
npm --prefix PaymentGateway.Frontend run test:e2e
```

---

## 3. Master Documentation Index

- Architecture & Setup: [README.md](README.md), [ARCHITECTURE.md](ARCHITECTURE.md), [API_DOCUMENTATION.md](API_DOCUMENTATION.md), [DATABASE_DOCUMENTATION.md](DATABASE_DOCUMENTATION.md)
- Security, MFA & Compliance: [SECURITY.md](SECURITY.md), [COMPLIANCE_GOVERNANCE.md](COMPLIANCE_GOVERNANCE.md), [ADMIN_MFA.md](ADMIN_MFA.md)
- Integrations: [RAZORPAY_INTEGRATION.md](RAZORPAY_INTEGRATION.md), [EMAIL_INTEGRATION.md](EMAIL_INTEGRATION.md), [PAYMENT_CERTIFICATION.md](PAYMENT_CERTIFICATION.md)
- Operations, DR & Monitoring: [DEPLOYMENT.md](DEPLOYMENT.md), [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md), [OBSERVABILITY.md](OBSERVABILITY.md), [HEALTH-CHECKS.md](HEALTH-CHECKS.md), [TROUBLESHOOTING.md](TROUBLESHOOTING.md)
- Quality, Performance & Handover: [TESTING.md](TESTING.md), [PERFORMANCE_TESTING.md](PERFORMANCE_TESTING.md), [UAT_ACCEPTANCE.md](UAT_ACCEPTANCE.md), [CI_CD.md](CI_CD.md)

---

## 4. External Production Prerequisites (Out of Local Dev Scope)
Before any future non-local production launch (requires explicit organizational authorization):
1. Inject vault-managed secrets (`Jwt:SigningKey`, `Security:MerchantCredentialPepper`, `Security:WebhookSecretEncryptionKey`, `Security:MfaEncryptionKey`) — enforced fail-closed by `ProductionConfigValidator`.
2. Provision external Razorpay Live/Sandbox credentials (live mode requires lifting the explicit `RazorpayConfigValidator` `Mode=Live` restriction only after qualified PSP sign-off) and production `SendGrid` API credentials.
3. Configure HTTPS/TLS termination at an upstream ingress/reverse proxy and attach valid certificates.
4. Obtain independent qualified PCI DSS / SOC 2 / legal compliance review appropriate to hosting jurisdiction and operating model.

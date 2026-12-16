# Testing Guide

## 1. Test Suites Overview

### Backend (`PaymentGateway.sln` — xUnit + SQL Server)
- **`PaymentGateway.Domain.Tests`:** Value objects (`Currency`, `Money`, `OpaqueId`), payment lifecycle transitions, refund balance invariants.
- **`PaymentGateway.Application.Tests`:** FluentValidation rules across merchants, credentials, payments, refunds, webhooks, monitoring queries, and password/auth policies.
- **`PaymentGateway.Infrastructure.Tests`:** Cryptographic key/password hashing, `Rfc6238TotpService` & `MfaSecretProtector` & `SendGridEmailSender` & `TransactionalEmailTemplateService` (`EmailAndTotpSecurityTests`), `DiagnosticSanitizer` & `SensitiveDataDestructuringPolicy` redaction, `MockPaymentProvider`, `RazorpayPaymentProvider` & `RazorpayWebhookHandler` (`RazorpayProviderTests`), SSRF/HMAC webhook security, EF Core SQL Server schema constraints, `OutboxProcessor`/`WebhookDeliveryProcessor`/`ReconciliationProcessor` worker tests.
- **`PaymentGateway.API.IntegrationTests`:** Real ASP.NET Core `WebApplicationFactory` + isolated SQL Server test databases per suite covering Health/System, Merchant/API Key auth, Payments/Idempotency, Refunds/Partial concurrency, Webhooks, `RazorpayIntegrationTests` (HTTP-mocked Razorpay Orders, `/verify`, Webhooks, Partial/Full Refunds, and Mock co-existence), Admin Payments/Refunds/Webhooks/Credentials/Monitoring, JWT/Cookie/CSRF/RBAC (`AdminAuthIntegrationTests`), Transactional Email delivery/retries & Admin TOTP MFA enrollment/challenge/replay/recovery/SuperAdmin reset (`EmailAndMfaIntegrationTests`), Production/Staging config validation (`ProductionConfigurationTests`), and the 17-step end-to-end operational workflow (`EndToEndGatewayWorkflowTests`).

### Frontend (`PaymentGateway.Frontend` — Vitest + React Testing Library)
- TypeScript compiler validation (`tsc -b --noEmit`)
- Axios interceptor, JWT refresh, `GET`-only transient retry, `401`/`403` isolation (`apiClient.test.ts`)
- Razorpay Checkout SDK integration & server verification flow (`razorpayCheckout.test.tsx`)
- Protected routes, login, RBAC, password change & reset (`authAndRoutes.test.tsx`, `authPhase710.test.tsx`)
- MFA challenge login, mandatory enrollment redirect, local QR & one-time recovery code management, and password reset token URL cleanup (`mfaAndEmail.test.tsx`)
- Functional module suites (`dashboardPage`, `merchantManagement`, `paymentsAndTransactions`, `refundManagement`, `webhookManagement`, `apiCredentialManagement`, `monitoringPages`, `pagesIntegration`)

---

## 2. Execution Commands

```powershell
# Backend (requires reachable SQL Server instance)
dotnet restore PaymentGateway.sln
dotnet build PaymentGateway.sln --no-restore
dotnet test PaymentGateway.sln --no-build

# Staging verification (requires local SQL Server + .NET SDK + Vite build)
# See DEPLOYMENT.md for explicit migration (`dotnet ef database update`), backup/restore SQL commands,
# and containerized smoke tests (`docker compose config`, `docker compose up -d`).

# Frontend
Set-Location PaymentGateway.Frontend
npm ci
npm audit --audit-level=high
npm run typecheck
npm test
npm run build
```

> **Safety Note:** Never point integration tests at Staging or Production databases — tests execute `MigrateAsync()` and `EnsureDeletedAsync()` against uniquely named databases. Never run load tests against production infrastructure.


## Phase 7.16 — Enterprise Automated Testing, Code Coverage & Quality Gate

### Test Architecture & Projects

- **Backend Unit & Domain Tests** (`tests/PaymentGateway.Domain.Tests`, `tests/PaymentGateway.Application.Tests`): Fast, dependency-isolated verification of payment/refund state machines, currency minor-unit exponents, `Money`/`OpaqueId` invariants, `PaymentDomainRules`, request validation, idempotency semantics, and worker/provider abstractions.
- **SQL Server Integration & Security Regression Tests** (`tests/PaymentGateway.Infrastructure.Tests`, `tests/PaymentGateway.API.IntegrationTests`): Isolated per-test SQL Server databases created with `MigrateAsync()` and dropped on disposal. Never targets `PaymentGatewayDb_Dev` or any staging/production database. Both projects include `xunit.runner.json` (`parallelizeTestCollections: false`) to prevent concurrent SQL Server `model` database lock timeouts during schema creation.
- **Frontend Unit & Component Integration Tests** (`PaymentGateway.Frontend/src/__tests__`): Vitest + Testing Library covering authentication, cookie/CSRF session restoration, MFA TOTP challenge/enrollment/recovery/disable/admin-reset, RBAC guards, Dashboard analytics, Merchants, Payments/Transactions, Refunds, Webhooks, API Credentials, and Monitoring views.
- **Playwright Browser E2E Suite** (`PaymentGateway.Frontend/e2e/gateway.e2e.spec.ts`): Full end-to-end Chrome/Chromium browser run against an ephemeral `PaymentGatewayDb_PlaywrightE2E_<timestamp>` database (migrated via `dotnet ef database update` and dropped cleanly in `global-teardown.ts`), using `MockPaymentProvider` (never live Razorpay or real transactional email). Verifies Admin login, SuperAdmin MFA enrollment & challenge login, Dashboard access, Merchant creation, API credential generation + Mock Payment creation, Partial Refund creation, Webhook endpoint verification, Audit log verification, and Logout + route protection.

### Code Coverage & Enforced Thresholds

Coverage excludes EF Core migrations (`coverlet.runsettings`) and non-runtime frontend scaffolding (`vitest.config.ts`). Aggregated module union coverage is checked via `scripts/verify-coverage.mjs --check`:

- `PaymentGateway.Domain`: >= 65% line coverage
- `PaymentGateway.Application`: >= 85% line coverage
- `PaymentGateway.Infrastructure`: >= 70% line coverage
- `PaymentGateway.API`: >= 80% line coverage
- `Frontend`: >= 65% line/statement coverage (also enforced in `vitest.config.ts`)

### Local Quality Gate Execution Commands (PowerShell)

```powershell
# 1. Restore, build, and audit backend packages
dotnet restore PaymentGateway.sln
dotnet build PaymentGateway.sln --no-restore
dotnet list PaymentGateway.sln package --vulnerable --include-transitive

# 2. Collect backend Cobertura XML coverage sequentially to avoid SQL Server CREATE DATABASE lock contention
Remove-Item -Recurse -Force TestResults/coverage -ErrorAction SilentlyContinue
dotnet test PaymentGateway.sln --no-build -m:1 --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage

# 3. Frontend security audit, typecheck, V8 coverage tests, and production bundle
npm --prefix PaymentGateway.Frontend audit --audit-level=high
npm --prefix PaymentGateway.Frontend run typecheck
npm --prefix PaymentGateway.Frontend run test:coverage
npm --prefix PaymentGateway.Frontend run build

# 4. Enforce combined backend + frontend coverage thresholds
node scripts/verify-coverage.mjs --check

# 5. Run full Playwright Browser E2E suite against isolated ephemeral test DB
npm --prefix PaymentGateway.Frontend run test:e2e
```

### CI/CD Pipeline Enforcement (`.github/workflows/ci.yml`)

- `backend`: builds Release, blocks on Moderate+ NuGet vulnerabilities, runs all 4 test projects with `coverlet.runsettings`, and uploads `backend-coverage`.
- `frontend`: runs `npm ci`, `npm audit --audit-level=high`, `npm run typecheck`, `npm run test:coverage`, `npm run build`, and uploads `frontend-coverage`.
- `quality-gate` (depends on `backend`, `frontend`, `security-hygiene`): executes `node scripts/verify-coverage.mjs --check` and runs Playwright Chromium E2E against a dedicated CI SQL Server 2022 service container (`E2E_SQL_CONNECTION_TEMPLATE`).
- `staging-deploy`: gated behind `backend`, `frontend`, `quality-gate`, `docker`, and `security-hygiene`.

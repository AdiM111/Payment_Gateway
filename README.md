# Enterprise Payment Gateway Platform

[![Payment Gateway CI](https://github.com/AdiM111/Payment_Gateway/actions/workflows/ci.yml/badge.svg)](https://github.com/AdiM111/Payment_Gateway/actions/workflows/ci.yml)
[![Docker Build Validation](https://github.com/AdiM111/Payment_Gateway/actions/workflows/docker-validation.yml/badge.svg)](https://github.com/AdiM111/Payment_Gateway/actions/workflows/docker-validation.yml)
[![Dependency Security Audit](https://github.com/AdiM111/Payment_Gateway/actions/workflows/security-audit.yml/badge.svg)](https://github.com/AdiM111/Payment_Gateway/actions/workflows/security-audit.yml)

A modular-monolith Payment Orchestration Platform built with **.NET 10**, **ASP.NET Core 10**, **Entity Framework Core 10 (SQL Server 2022)**, **Serilog**, **xUnit**, and **React 19 + TypeScript + Vite**.

---

## 1. Project Overview

The Payment Gateway coordinates merchant-facing payment operations with external Payment Service Providers (PSPs). It serves as the system of record for orchestration lifecycle states, cryptographic API credentials, idempotency guarantees, inbound provider webhook reconciliation, transactional outbox dispatch, retryable merchant webhook delivery, audit records, and administrative operations, while keeping sensitive cardholder input delegated to hosted provider tokenization/checkout flows.

---

## 2. Key Features

- Full payment orchestration lifecycle (`Created`, `RequiresAction`, `Processing`, `Authorized`, `Captured`, `Failed`, `Cancelled`, `PartiallyRefunded`, `Refunded`) with domain-enforced transitions
- Separate refund lifecycle (`Pending`, `Processing`, `Succeeded`, `Failed`) supporting full and multiple partial refunds with concurrency checks
- Strict per-merchant request idempotency (`Idempotency-Key` scoped by `MerchantId` + operation + canonical payload hash) returning safe replays or `409 Conflict`
- Cryptographic Merchant API Key authentication (non-secret lookup prefixes + salted PBKDF2-SHA512 verification + fine-grained `payments:*`, `refunds:*`, `webhooks:*` scopes)
- Admin Console RBAC (`SuperAdmin`, `Admin`, `Support`, `ReadOnly`), short-lived JWT access tokens, rotating `HttpOnly` / `SameSite=Strict` refresh tokens, CSRF checks, progressive lockout, and TOTP MFA + recovery codes
- Razorpay Sandbox provider adapter + deterministic `MockPaymentProvider` for isolated integration/E2E testing
- Signed inbound provider webhook inbox (`Provider + ProviderEventId` deduplication) and SSRF-safe signed outbound merchant webhook delivery via transactional outbox + background workers
- React 19 Admin Console covering Dashboard analytics, Merchants, Payments, Transactions, Refunds, Webhooks, API Credentials, System/Worker Health, Outbox, Reconciliation, Audit Logs, and MFA Management
- Multi-layer automated testing & CI quality gate (unit, SQL Server integration, security regression, Vitest component coverage, Playwright Chrome E2E, and Docker Compose orchestration)

---

## 3. Technology Stack

- **Backend:** .NET 10, ASP.NET Core 10 Web API, EF Core 10, SQL Server 2022, FluentValidation, MediatR, Serilog, Swashbuckle (Swagger/OpenAPI)
- **Frontend:** React 19, TypeScript, Vite 6, Axios, React Router, Recharts, Lucide Icons
- **Testing & Quality:** xUnit, Coverlet (Cobertura XML), Vitest (`@vitest/coverage-v8`), Testing Library, Playwright
- **Containers & CI:** Docker multi-stage images, Docker Compose, Nginx unprivileged, GitHub Actions, Trivy container scanning

---

## 4. Architecture Overview

Structured as a Clean Architecture modular monolith:
- **Dependency Flow:** `API` / `Worker` -> `Application` & `Infrastructure` -> `Domain` (zero infrastructure dependencies inside `Domain`).
- **Consistency Model:** Database writes + `OutboxMessage` + `AuditEntry` records commit atomically; background workers (`OutboxWorker`, `WebhookDeliveryWorker`, `ReconciliationWorker`, `GatewayFoundationWorker`) handle asynchronous event fan-out, exponential-backoff webhook retries, stale-payment reconciliation, and DB-backed health heartbeats.

---

## 5. Backend Project Structure

```text
src/
  PaymentGateway.Domain/           Entities, value objects (Money, Currency, OpaqueId), rules, state machines
  PaymentGateway.Application/      Use-case interfaces, DTOs, FluentValidation validators, MediatR behaviors
  PaymentGateway.Infrastructure/   EF Core DbContext, SQL configs, migrations, PBKDF2/AES-GCM crypto, Razorpay & Mock adapters, SendGrid/Dev email, outbox/delivery/reconciliation processors
  PaymentGateway.API/              HTTP v1 controllers, Auth/CSRF/Correlation/Exception middleware, Swagger, --migrate-only mode, ProductionConfigValidator
  PaymentGateway.Worker/           Independent background host executing OutboxWorker, WebhookDeliveryWorker, ReconciliationWorker, and dependency-aware WorkerHealthReporter
tests/
  PaymentGateway.Domain.Tests/
  PaymentGateway.Application.Tests/
  PaymentGateway.Infrastructure.Tests/
  PaymentGateway.API.IntegrationTests/
```

---

## 6. Frontend Project Structure

```text
PaymentGateway.Frontend/
  src/
    components/    Common UI shells, layout (Sidebar/Topbar), Dashboard charts/KPIs, Merchant/Payment components
    contexts/      Memory-only JWT/CSRF AuthContext (single-flight refresh, logout revocation) & ToastContext
    pages/         Login, Forgot/Reset/Change Password, MFA Management, Dashboard, Merchants, Payments, Transactions, Refunds, Webhooks, API Credentials, Audit/Outbox/Reconciliation/System Monitoring
    routes/        ProtectedRoute & lazy-loaded AppRoutes
    services/      Axios instance + interceptors + typed REST clients
    utils/         Currency/UTC formatters, analytics helpers, Razorpay Checkout SDK loader
    __tests__/     Vitest unit & component integration test suite
  e2e/             Playwright full-stack browser E2E tests with isolated ephemeral SQL Server DB setup/teardown
```

---

## 7. Database & Migrations

- Code-First SQL Server schema managed in `src/PaymentGateway.Infrastructure/Persistence/Migrations/`.
- Enforces unique constraints (`MerchantId + KeyHash`, `Provider + ProviderEventId`, `PaymentId + IdempotencyKey`, `MerchantId + MerchantReference`), positive amount/refund check constraints, optimistic concurrency (`RowVersion`), and minor-unit `bigint` money storage with ISO 4217 currency exponents (0, 2, 3 decimals).
- **Safe Migration Execution:** API replicas never auto-migrate on boot. Dedicated `dotnet run --project src/PaymentGateway.API -- --migrate-only` (and the Compose `migrator` service) applies migrations atomically under SQL Server's exclusive `sp_getapplock ('__EFMigrationsLock')`. See [DATABASE_DOCUMENTATION.md](DATABASE_DOCUMENTATION.md) and [DEPLOYMENT.md](DEPLOYMENT.md).

---

## 8. Authentication & MFA

- **Admin Auth (`/api/v1/auth/*`):** Salted PBKDF2-SHA512 password hashing (`310,000` default iterations), short-lived HMAC-SHA256 JWT access tokens stored exclusively in React memory, rotating hashed refresh tokens in `HttpOnly` + `SameSite=Strict` cookies, CSRF double-submit protection (`X-CSRF-Token`), and automatic token-family revocation on reuse detection.
- **TOTP MFA:** RFC 6238 TOTP secret encryption at rest (AES-256-GCM), replay-window step tracking, single-use hashed recovery codes, mandatory setup-restricted tokens until `SuperAdmin`/`Admin` enrollment completes, and SuperAdmin target MFA reset. See [ADMIN_MFA.md](ADMIN_MFA.md).

---

## 9. Merchant API Authentication

- `pg_test_...` / `pg_live_...` API keys lookup by non-secret prefix and verify against salted + peppered PBKDF2-SHA512 hashes in constant time.
- Supports expiration, instant revocation, key rotation, and strict backend tenant isolation across `MerchantId` claims (`payments:read`, `payments:write`, `refunds:read`, `refunds:write`, `webhooks:read`, `webhooks:write`). Never trust client-supplied `MerchantId` parameters.

---

## 10. Payment Processing

- `POST /api/v1/payments` requires an authenticated merchant (`payments:write`) and `Idempotency-Key` header.
- Records immutable `Payment` and `PaymentAttempt` entries, enforces merchant currency allowances and maximum payment limits, delegates to `IPaymentProvider`, and returns `202 Accepted` when asynchronous provider confirmation/redirect (`RequiresAction` / `Processing`) is required.

---

## 11. Refund Management

- `POST /api/v1/payments/{paymentId}/refunds` supports full and partial refunds against eligible `Captured` / `PartiallyRefunded` payments using minor-unit integer math and `RowVersion` concurrency protection.
- Accounts for both `Succeeded` and in-flight `Pending`/`Processing` refunds so concurrent calls cannot exceed the original payment's refundable balance.

---

## 12. Provider Webhooks

- `POST /api/v1/webhooks/{provider}` inspects the raw request body, applies request size limits, verifies constant-time provider HMAC signatures + replay timestamps, persists deduplicated `ProviderEvent` inbox entries (`Provider + ProviderEventId`), and reconciles payment/refund state through Domain rules.

---

## 13. Outbox & Background Workers

- Transactional `OutboxMessage` records enqueue alongside state updates and are fanned out to subscribed `MerchantWebhookEndpoints` with HMAC-SHA256 signatures and rotated secret overlap support.
- `WebhookDeliveryWorker` enforces SSRF protections (blocking private/loopback/link-local/metadata IPs), records delivery attempt history, pauses consistently failing endpoints, and retries with exponential backoff. `ReconciliationWorker` synchronizes stale pending operations with PSP status queries.

---

## 14. Razorpay Integration

- Implements Razorpay Sandbox integration (`Mode=Sandbox`, `rzp_test_*`) inside `PaymentGateway.Infrastructure`: Orders API creation, server-side Checkout signature verification (`HMAC-SHA256`), Payment status sync, `X-Razorpay-Signature` webhook verification, Refunds API, and frontend Checkout JS modal loader.
- Live-money processing (`Mode=Live`) is explicitly blocked by `RazorpayConfigValidator` in this release. See [RAZORPAY_INTEGRATION.md](RAZORPAY_INTEGRATION.md).

---

## 15. Transactional Email

- Provider-independent `IEmailSender` / `TransactionalEmailDeliveryService` supporting **SendGrid Mail Send v3** for Staging/Production and non-network **DevelopmentLog** transport locally.
- Sends password reset links (hashed single-use expiring tokens, generic non-enumerating API responses) and security alerts (MFA enrollment/disable/reset, password change, anomalous reuse). See [EMAIL_INTEGRATION.md](EMAIL_INTEGRATION.md).

---

## 16. Docker Setup

Multi-stage Dockerfiles (`src/PaymentGateway.API/Dockerfile`, `src/PaymentGateway.Worker/Dockerfile`, `PaymentGateway.Frontend/Dockerfile`), Nginx proxy (`PaymentGateway.Frontend/nginx.conf`), and hardened `docker-compose.yml` orchestrate `sqlserver`, one-shot `migrator`, `api`, `worker`, and `frontend`:

```powershell
Copy-Item .env.example .env   # Replace all <...> placeholders; NEVER commit .env
docker compose build
docker compose up -d
docker compose ps
docker compose logs -f
docker compose down          # Preserves DB volumes; NEVER run `down -v` casually
```

Full architecture, security exceptions, backup/restore procedures, and container sizing details are documented in [DEPLOYMENT.md](DEPLOYMENT.md).

---

## 17. Local Development Setup

### Prerequisites
- .NET 10 SDK (`dotnet --version`)
- SQL Server 2022 (`localhost`, Windows Integrated Security or SQL auth)
- Node.js 22+ & npm (`PaymentGateway.Frontend`)
- EF Core CLI (`dotnet tool install --global dotnet-ef --version 10.*`)

### Setup & Run
1. Configure local secrets strictly outside source control via [.NET User Secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) (see [src/PaymentGateway.API/appsettings.Development.example.json](src/PaymentGateway.API/appsettings.Development.example.json) and [ENVIRONMENT_VARIABLES.md](ENVIRONMENT_VARIABLES.md)).
   - Never commit `DevSeedAdmin` credentials, JWT signing keys, encryption keys, SendGrid keys, or Razorpay secrets.
2. Apply database migrations cleanly:
   ```powershell
   dotnet run --project src/PaymentGateway.API -- --migrate-only
   ```
3. Start the API, Worker, and Frontend:
   ```powershell
   dotnet run --project src/PaymentGateway.API --launch-profile http
   $env:DOTNET_ENVIRONMENT = "Development"; dotnet run --project src/PaymentGateway.Worker
   npm --prefix PaymentGateway.Frontend install
   npm --prefix PaymentGateway.Frontend run dev
   ```
   - API: `http://localhost:5085` (Swagger: `/swagger` in Development only)
   - Frontend Console: `http://localhost:5173`

---

## 18. Testing Instructions

```powershell
# Backend build & security audit
dotnet restore PaymentGateway.sln
dotnet build PaymentGateway.sln --no-restore
dotnet list PaymentGateway.sln package --vulnerable --include-transitive

# Backend unit & SQL Server integration suites (serialized -m:1 avoids SQL model DB lock contention)
dotnet test PaymentGateway.sln --no-build -m:1 --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage

# Frontend audit, typecheck, Vitest coverage suite & production build
npm --prefix PaymentGateway.Frontend audit --audit-level=high
npm --prefix PaymentGateway.Frontend run typecheck
npm --prefix PaymentGateway.Frontend run test:coverage
npm --prefix PaymentGateway.Frontend run build

# Combined coverage threshold gate & isolated Playwright Browser E2E
node scripts/verify-coverage.mjs --check
npm --prefix PaymentGateway.Frontend run test:e2e
```

See [TESTING.md](TESTING.md) and [TROUBLESHOOTING.md](TROUBLESHOOTING.md) for details.

### Automated CI/CD Pipeline
GitHub Actions validates backend/frontend builds, SQL Server integration tests, coverage thresholds, Playwright Chromium E2E, Docker Compose/Buildx + Trivy scans, and NuGet/npm security audits across [`.github/workflows/ci.yml`](.github/workflows/ci.yml), [`docker-validation.yml`](.github/workflows/docker-validation.yml), and [`security-audit.yml`](.github/workflows/security-audit.yml). See **[CI_CD.md](CI_CD.md)** for branch protection, environments, secrets checklist, and GHCR notes.

---

## 19. Environment Variable Reference

Complete configuration matrix across `Development`, `Testing`, `Staging`, `Production`, and Docker Compose is maintained in [ENVIRONMENT_VARIABLES.md](ENVIRONMENT_VARIABLES.md) alongside placeholder templates [`.env.example`](.env.example), [`.env.docker.example`](.env.docker.example), and [`.env.staging.example`](.env.staging.example).

---

## 20. Security & Secrets Management

- Never store plaintext secrets, API keys, refresh tokens, password-reset tokens, or MFA secrets in source control, logs, or frontend storage (`localStorage`/`sessionStorage`).
- Use `dotnet user-secrets` for local API/Worker secrets and external vaults (Azure Key Vault, AWS Secrets Manager, Kubernetes Secrets) in Staging/Production.
- `ProductionConfigValidator` and `WorkerConfigValidator` fail startup closed when placeholders or invalid encryption/JWT keys remain outside `Development`/`Testing`. See [SECURITY.md](SECURITY.md).

---

## 21. API & Enterprise Handover Documentation

- Complete endpoint contracts, scopes, headers, idempotency rules, and status codes: **[API_DOCUMENTATION.md](API_DOCUMENTATION.md)**
- Interactive Swagger / OpenAPI UI (enabled strictly in `Development` when configured): `http://localhost:5085/swagger`
- Compliance, Governance & Financial Controls: **[COMPLIANCE_GOVERNANCE.md](COMPLIANCE_GOVERNANCE.md)**, **[PAYMENT_CERTIFICATION.md](PAYMENT_CERTIFICATION.md)**
- Operations, Backup/DR & Performance: **[DISASTER_RECOVERY.md](DISASTER_RECOVERY.md)**, **[PERFORMANCE_TESTING.md](PERFORMANCE_TESTING.md)**
- Final UAT & Project Handover: **[UAT_ACCEPTANCE.md](UAT_ACCEPTANCE.md)**, **[FINAL_HANDOVER.md](FINAL_HANDOVER.md)**

---

## 22. Known Limitations

- **External PSP & Live Email Scope:** Payment integration supports `MockPaymentProvider` and Razorpay `Sandbox` (`rzp_test_*`); live-money Razorpay (`Mode=Live`) is intentionally blocked. Live Razorpay Sandbox and SendGrid external API calls require environment-injected credentials and were tested locally with mocked HTTP boundaries.
- **Docker Engine Runtime & Live GitHub Actions Execution:** Dockerfiles, hardened `docker-compose.yml`, Nginx proxy config, and `.github/workflows/ci.yml` quality-gate/Trivy pipelines are validated structurally and backed by host builds/tests, while container runtime execution (`docker compose up -d`) and live GitHub Actions runner checks require a Docker-enabled host / remote CI trigger.
- **TLS Termination:** Container Nginx serves plain HTTP internally (`:8080`); production/external Staging deployments require mounting valid TLS certificates or terminating HTTPS at an upstream load balancer (`X-Forwarded-Proto: https`).

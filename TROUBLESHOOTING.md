# Troubleshooting Guide

## 1. Startup Fails Immediately in Staging / Production
- **Symptom:** `InvalidOperationException: Startup blocked in 'Staging'/'Production' due to invalid configuration...` (from `ProductionConfigValidator` in API or `WorkerConfigValidator` in Worker).
- **Cause:** Template placeholders (`<STAGING_SQL_SERVER_HOST>`), short/empty `Jwt:SigningKey` (< 32 UTF-8 bytes), missing `Security:MerchantCredentialPepper`, invalid 32-byte Base64 `Security:WebhookSecretEncryptionKey`, wildcard/empty `Cors:AllowedOrigins`, or weakened `AdminAuth`/`AuthCookies` flags in Production.
- **Resolution:** Inject all required values from [ENVIRONMENT_VARIABLES.md](ENVIRONMENT_VARIABLES.md) via environment variables or secret manager.

## 2. Refresh Cookie Missing Over HTTP in Staging (`401 missing_refresh_token`)
- **Symptom:** `POST /api/v1/auth/login` succeeds in `Staging`, but browsers or `HttpClient` do not return `pg_refresh_token` on `POST /api/v1/auth/refresh`.
- **Cause:** `AuthController` enforces `Secure=true` on auth cookies whenever environment is neither `Development` nor `Testing`. Plain HTTP (`http://`) clients will not transmit `Secure` cookies.
- **Resolution:** Terminate TLS (`https://`) at Nginx or ingress using the HTTPS block in `PaymentGateway.Frontend/nginx.conf` and forward `X-Forwarded-Proto: https` with `ReverseProxy:TrustProxyHeaders=true`.

## 3. Initial `POST /api/v1/admin/users/bootstrap` Returns `401` in Staging
- **Symptom:** Calling `/api/v1/admin/users/bootstrap` with `X-Admin-Key` fails with `Static provisioning keys are disabled...` in `Staging`.
- **Cause:** `AdminAuthenticationHandler` rejects static provisioning keys outside `Development`/`Testing` whenever `AdminAuth:RequireMfaInProduction=true` or `AllowStaticProvisioningKey=false`.
- **Resolution:** Temporarily set `AdminAuth__Enabled=true`, `AdminAuth__AllowStaticProvisioningKey=true`, `AdminAuth__RequireMfaInProduction=false`, and `AdminAuth__ProvisioningKeyHash` only to bootstrap the first `SuperAdmin`, then immediately lock all three back to production-safe defaults (`false`/`false`/`true`).

## 4. `PendingModelChangesWarning` or Missing Table Errors
- **Symptom:** SQL errors (`Invalid object name 'WorkerHeartbeats'` or `'AdminUsers'`) on startup or `/health/ready` returning `503`.
- **Resolution:** Automatic startup migration is intentionally disabled. Run:
  ```powershell
  dotnet ef database update --project src/PaymentGateway.Infrastructure --startup-project src/PaymentGateway.API
  ```

## 5. Refresh Endpoint Returns `403 Forbidden` (`csrf_validation_failed`)
- **Symptom:** `POST /api/v1/auth/refresh` or `/logout` returns `403`.
- **Cause:** Missing `X-CSRF-Token` matching `pg_csrf_token`, mismatched CORS origin, or Nginx dropping forwarded headers.
- **Resolution:** Ensure `Cors:AllowedOrigins` matches the exact frontend scheme/host/port, Axios sends `withCredentials: true`, and Nginx preserves `Host`, `X-Forwarded-For`, and `X-Forwarded-Proto`.

## 6. `WorkerHealth` Shows `Unavailable` or `Stale`
- **Symptom:** `GET /api/v1/admin/workers/health` reports `Unavailable`/`Stale` or empty `Workers`.
- **Resolution:** Confirm `PaymentGateway.Worker` is running against the exact same `ConnectionStrings:Payments` database as `PaymentGateway.API` and inspect Worker logs for `WorkerConfigValidator` or SQL connection errors.

## 7. `WebhookDelivery` Blocked or Permanently Failed
- **Symptom:** Outbound deliveries record `SsrfBlocked` or retry exhaustion.
- **Resolution:** Ensure merchant webhook URLs resolve strictly to public HTTPS endpoints (non-private IPs, no `localhost`/`.local`/`.internal`), inspect sanitized `LastError` via Admin Deliveries, update the endpoint URL if needed, and use Admin manual retry.


## Phase 7.16 — Automated Testing, SQL Server Contention & Playwright E2E Troubleshooting

1. **SQL Server `Execution Timeout Expired` during `MigrateAsync()` in `dotnet test`:**
   - **Cause:** Running `Infrastructure.Tests` and `API.IntegrationTests` concurrently causes simultaneous `CREATE DATABASE` locks against SQL Server's `model` database under coverage profiler overhead.
   - **Resolution:** Both projects ship `xunit.runner.json` (`"parallelizeTestCollections": false`). Run solution-wide coverage tests sequentially via `-m:1` (`dotnet test PaymentGateway.sln --no-build -m:1 ...`).

2. **Playwright E2E fails `dotnet ef database update` or `DROP DATABASE` in `global-setup.ts` / `global-teardown.ts`:**
   - **Cause:** Local SQL Server unavailable, `dotnet-ef` not installed (`dotnet tool install --global dotnet-ef --version 10.*`), or wrong connection string template on non-Windows hosts.
   - **Resolution:** Set `E2E_SQL_CONNECTION_TEMPLATE` (containing `{DB}`, e.g. `Server=localhost,1433;Database={DB};User Id=sa;Password=...;TrustServerCertificate=True;`), ensure port `5095` (E2E API) and `4173` (E2E UI) are free, and confirm Chrome is installed locally on Windows (CI uses Playwright's installed Chromium).

3. **Backend build fails with locked `.dll` / `.exe` files on Windows (`MSB3021` / `MSB3027`):**
   - **Cause:** Local `PaymentGateway.API` or `PaymentGateway.Worker` dev process is still running from `bin/Debug/net10.0/`.
   - **Resolution:** Stop running local API and Worker processes before building `Debug`, then restart them afterward if continuing manual local testing.

4. **Frontend `verify-coverage.mjs --check` fails because `coverage-summary.json` or `coverage.cobertura.xml` is missing:**
   - **Resolution:** Clean `TestResults/coverage`, re-run `dotnet test ... --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage` and `npm --prefix PaymentGateway.Frontend run test:coverage` before invoking `node scripts/verify-coverage.mjs --check`.


## Phase 7.17 — Docker, Compose, Nginx & Migration Troubleshooting

1. **SQL Server 2022 container exits immediately (`status=exited (1)`):**
   - **Cause:** Docker host/WSL2 memory limit below SQL Server 2022's ~2 GB Linux requirement or invalid `MSSQL_SA_PASSWORD` complexity.
   - **Resolution:** Ensure Docker Desktop/Engine allocates >= 2 GB RAM cleanly and `MSSQL_SA_PASSWORD` satisfies SQL Server complexity rules (uppercase, lowercase, digits, symbols, >= 8 chars).

2. **`migrator` service exits non-zero preventing `api` / `worker` startup:**
   - **Cause:** Missing/placeholder `ConnectionStrings:Payments`, invalid `MSSQL_SA_PASSWORD`, or SQL Server still initializing.
   - **Resolution:** Run `docker compose logs migrator` and `docker compose ps sqlserver`. Verify `.env` has no `<...>` placeholders and re-run `docker compose up -d`.

3. **`worker` container flips to `unhealthy`:**
   - **Cause:** `/tmp/pg-worker-health.json` was marked `"healthy":false` or stale (> 2 minutes) because SQL Server became unreachable or Worker heartbeat queries failed.
   - **Resolution:** Check `docker compose logs worker` and `docker compose ps sqlserver`; ensure `gateway-db` connectivity and `ConnectionStrings__Payments` match `sqlserver`.

4. **Admin login succeeds in browser via HTTP Compose (`http://localhost:3000`), but refresh/CSRF cookies are rejected on HTTP:**
   - **Cause:** `AuthController` enforces `Secure=true` on refresh/CSRF cookies outside `Development`/`Testing` unless running over `https://` (or `Testing`/TLS reverse proxy).
   - **Resolution:** Configure TLS termination with valid certificates in Nginx (or upstream load balancer sending `X-Forwarded-Proto: https`) for `Staging`/`Production`. Never weaken `AuthCookies__ForceSecureCookies` in Staging or Production.

5. **Docker Engine unavailable on Windows workstation:**
   - **Cause:** Docker Desktop / container engine is not installed or stopped locally.
   - **Resolution:** Install/start Docker Engine (with WSL2 backend on Windows) or execute the CI workflow on GitHub Actions Linux runners, then run `docker compose build` and `docker compose up -d` from `d:\Payment Gateway project`.

## Phase 7.20 — Observability, Correlation ID & Monitoring Troubleshooting

1. **Correlating a Frontend API Failure with Server Logs / Audit Entries:**
   - Check the **Correlation ID** printed inside the UI `ErrorBanner`, `ErrorBoundary`, or **Frontend Session Diagnostics** panel at `/admin/logs`, then enter it in the **Recent Application Logs** (`Correlation ID search`) or **Audit Logs** filter. Every `X-Correlation-Id` response header matches the backend `CorrelationId` Serilog property.
2. **Recent Application Logs Panel Empty After API Restart in Read-Only Container:**
   - In read-only containers (`read_only: true`), `Observability:LogDirectory` can point to `/tmp/logs` or rely on the in-memory bounded ring buffer (`ApplicationLogStore`); historical file logs before restart are retained on stdout / collector when file logging is disabled.
3. **`Observability:OtlpEndpoint` Set When Collector Is Offline:**
   - OTLP export runs asynchronously without throwing on startup; `/health/live` and `/health/ready` remain healthy and payment processing is unaffected. Remove or clear `Observability:OtlpEndpoint` for standalone local development.

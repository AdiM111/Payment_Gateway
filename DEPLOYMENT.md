# Enterprise Docker, Staging Deployment & Rollback Guide

> **Policy Notice:** Automated CI/CD builds, scans, tests, and packages all components without automatically deploying to Production. Staging deployments require manual GitHub Environment (`staging`) approval or explicit infrastructure authorization. Production launch remains subject to external secret vaulting, TLS certificate provisioning, live SendGrid/Razorpay key review, and infrastructure verification.

---

## 1. Docker & Container Architecture

The containerized stack in [`docker-compose.yml`](docker-compose.yml) orchestrates 5 services across 3 isolated Docker bridge networks:

- **`sqlserver` (`mcr.microsoft.com/mssql/server:2022-latest`):**
  - Attached **exclusively** to `gateway-db` (`internal: true`), with `expose: ["1433"]` and **zero public host ports**.
  - Persists database files and backups in named volumes `sqlserver_data` (`/var/opt/mssql`) and `sqlserver_backup` (`/var/opt/mssql/backup`).
  - Resource sizing: SQL Server 2022 on Linux requires at least `2 GB` host memory (`reservations.memory: 1024M`, `limits.memory: 2048M`, `limits.cpus: 1.50` configured in Compose).
- **`migrator` (One-shot EF Core migrator reusing [`src/PaymentGateway.API/Dockerfile`](src/PaymentGateway.API/Dockerfile)):**
  - Executes `dotnet PaymentGateway.API.dll --migrate-only` once after `sqlserver` reports `healthy`, exits `0` cleanly (`restart: "no"`), and blocks `api` and `worker` startup (`condition: service_completed_successfully`) if migration fails.
  - Only needs `ConnectionStrings__Payments` on `gateway-db` (least-privilege isolation — no JWT, Razorpay, or SendGrid secrets required).
- **`api` ([`src/PaymentGateway.API/Dockerfile`](src/PaymentGateway.API/Dockerfile)):**
  - Multi-stage `.NET 10`: `sdk:10.0` (`restore` -> `build` -> `publish`) -> `aspnet:10.0` runtime running as non-root `$APP_UID` on internal port `8080`.
  - Never executes `MigrateAsync()` during HTTP startup, preventing concurrent migration races across horizontal replicas.
  - Enforces fail-closed `ProductionConfigValidator`, `UseForwardedHeaders()`, `DOTNET_EnableDiagnostics=0`, graceful `ShutdownTimeout=25s` (`stop_grace_period: 30s`), and `HEALTHCHECK` against `/health/ready` (Compose) / `/health/live` (image default).
- **`worker` ([`src/PaymentGateway.Worker/Dockerfile`](src/PaymentGateway.Worker/Dockerfile)):**
  - Multi-stage `.NET 10`: `sdk:10.0` -> `runtime:10.0` running as non-root `$APP_UID` with `DOTNET_EnableDiagnostics=0` and `ShutdownTimeout=25s` (`stop_grace_period: 30s`).
  - Executes `OutboxWorker`, `WebhookDeliveryWorker`, `ReconciliationWorker`, and `GatewayFoundationWorker`.
  - **Dependency-aware Health Check:** `WorkerHealthReporter` verifies SQL Server reachability (`CanConnectAsync`), persists heartbeats to `WorkerHeartbeats`, and atomically writes `/tmp/pg-worker-health.json` (`"healthy":true`). The container `HEALTHCHECK` fails (`unhealthy`) if PID 1 exits, SQL Server is unreachable, or the probe file has not refreshed cleanly within 2 minutes.
- **`frontend` ([`PaymentGateway.Frontend/Dockerfile`](PaymentGateway.Frontend/Dockerfile) & [`PaymentGateway.Frontend/nginx.conf`](PaymentGateway.Frontend/nginx.conf)):**
  - Multi-stage build (`node:22-alpine` -> `nginxinc/nginx-unprivileged:alpine`) running as non-root Nginx (`UID 101`) on container port `8080` (`${FRONTEND_PORT:-3000}:8080`).
  - Only container attached to external ingress (`gateway-edge`); proxies `/api/` and `/health/` to `http://api:8080` over `gateway-app`, disables `/swagger` externally (`404`), serves static SPA routes with `try_files $uri $uri/ /index.html`, enforces `client_max_body_size 1m`, `server_tokens off`, explicit timeouts (`5s` connect, `30s` send/read), and CSP + security headers.
  - **TLS Notice:** HTTP is served cleanly inside Compose for local/behind-LB testing. Do **not** treat HTTP mode as TLS-ready externally: mount certificates at `/etc/nginx/certs/` and enable the HTTPS server block documented inside `PaymentGateway.Frontend/nginx.conf` (or terminate TLS on an upstream ingress load balancer) before exposing externally.

---

## 2. Container Security Hardening & Documented Exceptions

- **Non-root Execution:** `api`, `migrator`, and `worker` run as `$APP_UID`; `frontend` uses `nginxinc/nginx-unprivileged:alpine`.
- **Immutable Filesystems & Capability Drops:** `migrator`, `api`, `worker`, and `frontend` configure `read_only: true`, `cap_drop: ["ALL"]`, `security_opt: ["no-new-privileges:true"]`, and scoped `noexec,nosuid` `tmpfs` mounts (`/tmp`, plus `/var/cache/nginx` and `/var/run` for Nginx).
- **Secrets Exclusion:** `.dockerignore` blocks `.env`, `.env.*`, `**/secrets/`, `**/*.secrets.json`, `**/*.pfx`, `**/*.key`, `**/*.pem`, test outputs, and build artifacts; `.NET` User Secrets live outside the repository and never enter images. `DevSeedAdmin__Enabled` is explicitly forced `"false"` inside Compose `api`.
- **Image Vulnerability Scanning:** `.github/workflows/ci.yml` executes `aquasecurity/trivy-action` (`CRITICAL,HIGH`, failing CI on fixable OS/library vulnerabilities) on built `api`, `worker`, and `frontend` images.
- **Documented Security Exception:** `sqlserver` (`mcr.microsoft.com/mssql/server:2022-latest`) requires writable named volumes (`sqlserver_data`, `sqlserver_backup`) rather than a read-only root/data filesystem and runs with the vendor image's default user/capability profile; risk is mitigated by isolating `sqlserver` exclusively onto the `gateway-db` (`internal: true`) network with no published host ports.

---

## 3. Local Docker Compose Commands

Run from repository root (`d:\Payment Gateway project`, Compose file: [`docker-compose.yml`](docker-compose.yml)):

```powershell
# 0. Create local integration .env from safe template (NEVER commit .env)
Copy-Item .env.example .env

# 1. Validate rendered Compose configuration
docker compose config

# 2. Build API, Worker, and Frontend images
docker compose build

# 3. Start SQL Server, run one-shot migrator, then start API, Worker, and Frontend
docker compose up -d

# 4. Inspect running containers and health status
docker compose ps

# 5. Stream logs across services or target individual containers
docker compose logs -f
docker compose logs -f api
docker compose logs -f worker

# 6. Graceful shutdown (preserves named database volumes)
docker compose down
```

> **CRITICAL DATA WARNING:** NEVER run `docker compose down -v` casually. Passing `-v` deletes named Docker volumes (`sqlserver_data` and `sqlserver_backup`) and permanently destroys persisted database data.

### Individual Image Builds (Optional)

```powershell
docker build -f src/PaymentGateway.API/Dockerfile -t paymentgateway-api:staging .
docker build -f src/PaymentGateway.Worker/Dockerfile -t paymentgateway-worker:staging .
docker build -f PaymentGateway.Frontend/Dockerfile -t paymentgateway-frontend:staging .
```

---

## 4. Database Migration Strategy, Persistence, Backup & Rollback

### Safe Migration Strategy

1. **Zero Concurrent Replica Races:** Normal `PaymentGateway.API` startup never calls `Database.MigrateAsync()`.
2. **Exclusive SQL App Lock:** The dedicated `migrator` service runs `dotnet PaymentGateway.API.dll --migrate-only`, which executes `Database.MigrateAsync()` inside SQL Server's exclusive `sp_getapplock` (`__EFMigrationsLock`) and fails closed before API or Worker traffic starts if any migration errors.
3. **Manual Operator Execution:** Operators can also trigger migrations explicitly without `dotnet-ef` installed on target hosts:
   ```powershell
   docker compose run --rm migrator
   # or directly against a target SQL Server via environment variables:
   dotnet run --project src/PaymentGateway.API -- --migrate-only
   ```

### Pre-Deployment Backup & Restore Verification

```sql
BACKUP DATABASE [PaymentGatewayDb_Staging]
TO DISK = N'/var/opt/mssql/backup/PaymentGatewayDb_Staging_PreDeploy.bak'
WITH CHECKSUM, INIT, STATS = 25;

RESTORE VERIFYONLY
FROM DISK = N'/var/opt/mssql/backup/PaymentGatewayDb_Staging_PreDeploy.bak'
WITH CHECKSUM;
```

```sql
RESTORE DATABASE [PaymentGatewayDb_Staging_Restored]
FROM DISK = N'/var/opt/mssql/backup/PaymentGatewayDb_Staging_PreDeploy.bak'
WITH MOVE N'PaymentGatewayDb_Staging' TO N'/var/opt/mssql/data/PaymentGatewayDb_Staging_Restored.mdf',
     MOVE N'PaymentGatewayDb_Staging_log' TO N'/var/opt/mssql/data/PaymentGatewayDb_Staging_Restored_log.ldf',
     REPLACE, RECOVERY, STATS = 25;
```

### Rollback Limitations & Recovery Procedure

- EF Core down-migrations are **not** executed automatically on container downgrade because dropping columns or tables in live financial systems can cause irreversible data loss.
- Most additive migrations remain backward-compatible so rolling back container tags (`docker compose up -d --no-deps api worker frontend`) recovers immediately.
- If a full schema rollback is required: stop `api` and `worker` (`docker compose stop api worker`), restore the pre-deployment `.bak` archive from `sqlserver_backup`, deploy the prior container tags, and verify `/health/ready` plus `WorkerHeartbeats`.

---

## 5. Staging First-Boot Admin Bootstrap

1. Inject real secrets from your vault/orchestrator using [`.env.staging.example`](.env.staging.example) and [`ENVIRONMENT_VARIABLES.md`](ENVIRONMENT_VARIABLES.md).
2. During first Staging boot only, temporarily pass `AdminAuth__Enabled=true`, `AdminAuth__AllowStaticProvisioningKey=true`, `AdminAuth__RequireMfaInProduction=false`, and SHA-256 hex `AdminAuth__ProvisioningKeyHash`, call `POST /api/v1/admin/users/bootstrap`, then immediately restart with all three flags reset (`Enabled=false`, `AllowStaticProvisioningKey=false`, `RequireMfaInProduction=true`).
3. Verify `/health/live`, `/health/ready`, `/swagger` (`404`), and `GET /api/v1/admin/workers/health`.
4. Note: `DevSeedAdmin` executes strictly in `Development` when explicitly enabled via User Secrets/local dev configuration and is disabled in Docker/Staging/Production.

---

## 6. CI/CD Pipeline Summary (`.github/workflows/ci.yml`)

- **`backend`:** Restores, builds Release, fails on Moderate+ NuGet vulnerabilities, executes all 4 xUnit assemblies collecting Cobertura XML coverage, and publishes API/Worker artifacts.
- **`frontend`:** Runs `npm ci`, `npm audit --audit-level=high`, `npm run typecheck`, `npm run test:coverage`, and `npm run build`.
- **`security-hygiene`:** Scans source trees for committed private keys or live key prefixes.
- **`quality-gate`:** Enforces module coverage thresholds via `scripts/verify-coverage.mjs --check` and executes full Playwright Chromium browser E2E tests against an ephemeral CI SQL Server 2022 database.
- **`docker`:** Validates `docker compose config -q`, builds API, Worker, and Frontend images, and runs Trivy `CRITICAL,HIGH` vulnerability scans on all three images.
- **`staging-deploy`:** Gated manually behind `workflow_dispatch` (`deploy_staging=true`) and GitHub `staging` Environment approval.


---

## 7. Local Staging Environment Simulation (No Public Cloud / No Real TLS Required)

[`docker-compose.staging.yml`](docker-compose.staging.yml) and [`scripts/start-local-staging.ps1`](scripts/start-local-staging.ps1) isolate Local Staging completely from Development (`PaymentGatewayDb_Dev`) and Production (`PaymentGatewayDb_Prod`), with zero public ports and zero live-money or real-email side effects.

### Separation Summary

| Concern | Development | Local Staging | Production Template |
|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` | `Staging` | `Production` |
| Database | `PaymentGatewayDb_Dev` | `PaymentGatewayDb_LocalStaging` (`sqlserver_staging_data`) | `PaymentGatewayDb_Prod` (external SQL) |
| SuperAdmin Seeder (`DevSeedAdmin`) | Allowed locally via User Secrets | **Blocked** by `DevelopmentSuperAdminSeeder` + `ProductionConfigValidator` | **Blocked** |
| Email Transport | `DevelopmentLog` | `DevelopmentLog` (offline local simulation) or SendGrid | `SendGrid` |
| Cookies (`pg_refresh_token`, `pg_csrf_token`) | HTTP allowed (`ForceSecureCookies=false`) | HTTP local simulation via `AUTH_FORCE_SECURE_COOKIES=false`; `true` behind TLS | **Always `Secure=true`** |
| Host Ports | API `:5085`, Vite `:5173` | Docker Nginx `127.0.0.1:3001` (or host API `:5086`, Vite `:5174`) | External TLS ingress |

### Running Local Staging via Docker Compose (on Docker-Enabled Hosts)

```powershell
Copy-Item .env.staging.example .env.staging   # Replace <...> placeholders with Staging-only secrets; NEVER commit
docker compose -f docker-compose.staging.yml --env-file .env.staging build
docker compose -f docker-compose.staging.yml --env-file .env.staging up -d
docker compose -f docker-compose.staging.yml --env-file .env.staging ps
docker compose -f docker-compose.staging.yml --env-file .env.staging down   # Preserves sqlserver_staging_data volume
```

### Running Local Staging Directly on Windows (Without Docker)

```powershell
Copy-Item .env.staging.example .env.staging
Copy-Item PaymentGateway.Frontend/.env.staging.example PaymentGateway.Frontend/.env.staging
.\scripts\start-local-staging.ps1 -StartProcesses
npm --prefix PaymentGateway.Frontend run dev:staging
```

Manual initial Staging SuperAdmin creation uses `POST /api/v1/admin/users/bootstrap` with temporary `ADMIN_PROVISIONING_KEY_HASH` (never a hardcoded password), followed immediately by disabling `AdminAuth__Enabled` and `AdminAuth__AllowStaticProvisioningKey`.

# CI/CD Pipeline & Automated Release Validation Guide

## 1. Workflow Architecture

The repository organizes GitHub Actions workflows cleanly into three dedicated files under `.github/workflows/`:

| Workflow File | Name | Scope & Purpose |
|---|---|---|
| [`ci.yml`](.github/workflows/ci.yml) | **Payment Gateway CI** | .NET 10 restore/build/publish, SQL Server 2022 integration tests (`.trx` + Cobertura XML), React 19 `npm ci` / typecheck / Vitest coverage / Vite build, module coverage gate (`verify-coverage.mjs --check`), Playwright Chromium E2E, and manual `staging` approval gate |
| [`docker-validation.yml`](.github/workflows/docker-validation.yml) | **Docker Build Validation** | `docker compose config -q`, multi-stage Buildx builds (API, Worker, Frontend), non-root & image content hygiene checks, Trivy `CRITICAL,HIGH` scans, and gated optional GHCR publishing |
| [`security-audit.yml`](.github/workflows/security-audit.yml) | **Dependency Security Audit** | Direct & transitive NuGet vulnerability/deprecated/outdated reporting, `npm ci` + `npm audit`, repository secret hygiene scan, SHA-pinned workflow enforcement, and archived audit artifacts |

---

## 2. GitHub Actions Execution Flow

- **Triggers:**
  - `push` to `main`
  - `pull_request` targeting `main` (never uses `pull_request_target`)
  - `workflow_dispatch` (all workflows; `deploy_staging` in `ci.yml`, `publish_ghcr` in `docker-validation.yml`)
  - `schedule` (`0 4 * * 1`, weekly Monday security audit in `security-audit.yml`)
- **Concurrency:** Each workflow uses `cancel-in-progress: ${{ github.ref != 'refs/heads/main' }}` so superseded Pull Request runs cancel automatically without interrupting `main` branch builds.
- **DAG Dependencies (`ci.yml`):**
  1. `backend-build` -> `backend-tests` (isolated `mcr.microsoft.com/mssql/server:2022-latest` service container)
  2. `frontend-build` & `frontend-tests` run in parallel
  3. `quality-gate` depends on `backend-tests`, `frontend-tests`, `frontend-build` -> enforces `verify-coverage.mjs --check` and Playwright Browser E2E
  4. `staging-deploy` depends on all upstream CI jobs and executes **only** on explicit `workflow_dispatch` (`deploy_staging=true`) with manual GitHub Environment reviewer approval

---

## 3. Backend CI Commands

```bash
dotnet restore PaymentGateway.sln
dotnet build PaymentGateway.sln --configuration Release --no-restore
dotnet publish src/PaymentGateway.API/PaymentGateway.API.csproj -c Release -o artifacts/api --no-build
dotnet publish src/PaymentGateway.Worker/PaymentGateway.Worker.csproj -c Release -o artifacts/worker --no-build

dotnet test tests/PaymentGateway.Domain.Tests/PaymentGateway.Domain.Tests.csproj --configuration Release --no-build --verbosity normal --logger "trx;LogFileName=domain-tests.trx" --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage
dotnet test tests/PaymentGateway.Application.Tests/PaymentGateway.Application.Tests.csproj --configuration Release --no-build --verbosity normal --logger "trx;LogFileName=application-tests.trx" --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage
dotnet test tests/PaymentGateway.Infrastructure.Tests/PaymentGateway.Infrastructure.Tests.csproj --configuration Release --no-build --verbosity normal --logger "trx;LogFileName=infrastructure-tests.trx" --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage
dotnet test tests/PaymentGateway.API.IntegrationTests/PaymentGateway.API.IntegrationTests.csproj --configuration Release --no-build --verbosity normal --logger "trx;LogFileName=api-integration-tests.trx" --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/coverage
```

- All SQL Server tests connect strictly to the ephemeral GitHub Actions `sqlserver` container (`Server=localhost,1433;Database=PaymentGatewayDb_CI;...`), never a developer workstation database.
- Both `.trx` results and Cobertura coverage files upload to the `backend-coverage` artifact (`retention-days: 14`).

---

## 4. Frontend CI Commands

Run inside `PaymentGateway.Frontend/`:

```bash
npm ci
npm run typecheck
npm run test:coverage
npm run build
```

- Linting is covered cleanly through strict TypeScript typechecking (`tsc -b --noEmit`) configured in `tsconfig.json` (no separate ESLint script exists in `package.json`).
- Coverage uploads to `frontend-coverage` (`retention-days: 14`) and production output uploads to `frontend-dist` (`retention-days: 7`).

---

## 5. Docker Validation & Optional GHCR Process

In [`docker-validation.yml`](.github/workflows/docker-validation.yml):
1. Validates [`docker-compose.yml`](docker-compose.yml) via `docker compose config -q` using placeholder CI variables (no production secrets needed).
2. Builds `paymentgateway-api:ci`, `paymentgateway-worker:ci`, and `paymentgateway-frontend:ci` using Buildx + GHA cache.
3. Asserts non-root `USER` on every built image and checks final `/app` and `/usr/share/nginx/html` layers do not contain `.env*`, `*.secrets.json`, or `node_modules`.
4. Scans all 3 images with **Trivy** (`severity: CRITICAL,HIGH`, `ignore-unfixed: true`).
5. **Optional GHCR Publishing (`publish-ghcr`):**
   - Disabled by default (`if: ... vars.ENABLE_GHCR_PUBLISH == 'true'`).
   - Requires `main` branch push or manual dispatch (blocked on all Pull Requests) and grants `packages: write` exclusively to `publish-ghcr`.
   - Tags immutable `sha-<short>` and `sha-<full>` tags (never `latest`-only):
     - `ghcr.io/adim111/paymentgateway-api:sha-<commit>`
     - `ghcr.io/adim111/paymentgateway-worker:sha-<commit>`
     - `ghcr.io/adim111/paymentgateway-frontend:sha-<commit>`

---

## 6. Security & Dependency Audit Process

In [`security-audit.yml`](.github/workflows/security-audit.yml):
- **NuGet Audit:** Runs `dotnet list PaymentGateway.sln package --vulnerable --include-transitive` (fails CI on Moderate, High, or Critical advisories) and archives `--deprecated` & `--outdated` visibility reports.
- **npm Audit & Lockfile Integrity:** Verifies `package-lock.json` via `npm ci`, archives JSON report (`npm audit --json`), and fails CI on `npm audit --audit-level=high`.
- **Code & Workflow Hygiene:** Checks source and `.github/` for private keys, `pg_live_`, `SG.`, `rzp_live_`, rejects `pull_request_target`, and fails if any third-party `uses:` step is not pinned to a 40-character commit SHA.
- Never runs `npm audit fix --force` or blind dependency upgrades.

---

## 7. Required GitHub Secrets & Variables (Names Only)

Configure **Environment-scoped** values in GitHub **Settings -> Secrets and variables -> Actions** (never put real credentials in repository files or PR-accessible root secrets unless explicitly needed by non-privileged CI):

### Repository Variables (`Settings -> Variables -> Actions`)
- `ENABLE_GHCR_PUBLISH` — Set `"true"` only if GHCR package publishing from `main` is explicitly approved (default unset/`false`).

### Staging / Production Environment Secrets (Per Environment)
- `MSSQL_SA_PASSWORD` / `CONNECTION_STRING_PAYMENTS`
- `JWT_SIGNING_KEY`
- `MERCHANT_CREDENTIAL_PEPPER`
- `WEBHOOK_SECRET_ENCRYPTION_KEY`
- `MFA_ENCRYPTION_KEY`
- `EMAIL_SENDGRID_API_KEY`
- `RAZORPAY_KEY_ID`
- `RAZORPAY_KEY_SECRET`
- `RAZORPAY_WEBHOOK_SECRET`
- `DEPLOY_HOST_CREDENTIALS` (if automated remote host rollout is added later)

### Staging / Production Environment Variables
- `ASPNETCORE_ENVIRONMENT` (`Staging` or `Production`)
- `CORS_ALLOWED_ORIGIN`
- `EMAIL_PROVIDER` (`SendGrid`)
- `EMAIL_SENDER_EMAIL`
- `EMAIL_PUBLIC_BASE_URL`
- `RAZORPAY_ENABLED` / `RAZORPAY_MODE` (`Sandbox`)

*(Automated CI tests in `ci.yml` do not require any real cloud or provider secrets — they use isolated container credentials inside the job scope.)*

---

## 8. GitHub Environments Setup

Create three environments in **Settings -> Environments**:
1. **`development`**: Shared integration/sandbox validation; non-production secrets only.
2. **`staging`**: Required reviewers recommended; separate Staging DB, SendGrid, and Razorpay Sandbox credentials; `AUTH_FORCE_SECURE_COOKIES=true` over TLS.
3. **`production`**: **Mandatory required reviewers (manual approval)**, deployment branches restricted strictly to `main` (never PRs or feature branches), wait timer optional, completely isolated Production secrets and database. Automated Production deployment is intentionally **not** enabled in `ci.yml`.

---

## 9. Recommended Branch Protection Settings (`main`)

In **Settings -> Branches -> Branch protection rules** (for `main`):
- Enable **Require a pull request before merging** (at least `1` approving review, dismiss stale approvals on new commits).
- Enable **Require status checks to pass before merging** + **Require branches to be up to date before merging**, selecting exact check names:
  - `Backend Restore & Build`
  - `Backend Tests`
  - `Frontend Typecheck & Build`
  - `Frontend Tests`
  - `Coverage Thresholds & Playwright Browser E2E Gate`
  - `Docker Build Validation`
  - `Dependency Security Audit`
- Enable **Require conversation resolution before merging**.
- Disable **Allow force pushes** and **Allow deletions** (`Do not allow bypassing the above settings` recommended).

---

## 10. Inspecting Logs, Artifacts & Rerunning Failed Workflows

- **Inspecting Logs & Summaries:** Open **Actions -> <Workflow Run>** to read the rendered `$GITHUB_STEP_SUMMARY` table (commit SHA, branch, per-job outcomes) and download `backend-coverage`, `frontend-coverage`, `dependency-security-audit`, or `playwright-e2e-diagnostics` artifacts.
- **Troubleshooting Common Failures:**
  - *SQL Server container timeout / lock contention:* Ensure integration test projects keep `xunit.runner.json` (`parallelizeTestCollections: false`) and SQL Server container health checks succeeded before tests started.
  - *Coverage threshold gate failure:* Run `dotnet test ... --collect:"XPlat Code Coverage" --settings coverlet.runsettings` + `npm run test:coverage` + `node scripts/verify-coverage.mjs --check` locally to pinpoint uncovered files.
  - *Playwright E2E failure:* Download the `playwright-e2e-diagnostics` artifact (`trace.zip`, failure screenshot, `error-context.md`) and inspect with `npx playwright show-trace`.
  - *Trivy or NuGet/npm vulnerability failure:* Review `dependency-security-audit` artifact (`nuget-vulnerable.txt`, `npm-audit.txt`) or Trivy job logs; upgrade targeted packages carefully and re-verify tests before merging.
- **Safely Rerunning Failed Workflows:**
  - Only use **Re-run failed jobs** for transient runner/network issues (e.g., NuGet/npm registry or Playwright download hiccup).
  - Never rerun a stale workflow after new commits exist on the branch; push or pull latest commits first so CI validates current HEAD.
  - Never manually bypass required status checks on `main`.

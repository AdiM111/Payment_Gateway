# Phase 7.23 — Performance & Load Testing Guide

## 1. Scope & Environment Restrictions
This suite evaluates local Payment Gateway API, SQL Server, Background Worker, and React/Vite frontend performance on the developer workstation without Docker, containers, cloud infrastructure, paid load-testing tools, or real payment credentials.

- **Environment:** `.NET 10.0.12` (4 logical cores, Windows), `PaymentGateway.API` (`Release`), local `SQL Server 2022 Developer Edition`, `MockPaymentProvider` (`SimulatedLatencyMs = 0`).
- **Financial & Data Safety:** Runs against an isolated ephemeral SQL Server database (`PaymentGatewayDb_Perf_<guid>`) created with EF Core migrations, seeded with synthetic tenants/payments/refunds, and dropped automatically on exit. `PaymentGatewayDb_Dev` is never modified or polluted.

---

## 2. Tool Selection & Local Execution Commands

### Selected Load-Testing Tool: **NBomber (`6.7.1`) + NBomber.Http (`7.0.0`)**
Chosen over external tools (`k6`, `Apache JMeter`, which are not installed locally) because NBomber restores natively via NuGet inside `.NET 10`, requires zero external installers, simulates Levels 1–6 (constant VUs, ramping stress, spike bursts, endurance, recovery), outputs machine-readable reports, and co-ordinates directly with SQL Server DMV telemetry (`sys.dm_exec_query_stats`, `sys.dm_exec_sessions`) and worker batch benchmarks.

### Configuration
Parameters are stored in [`perf/PaymentGateway.PerformanceTests/perfconfig.json`](perf/PaymentGateway.PerformanceTests/perfconfig.json) (virtual users, stage durations, seed volume, worker batch sizes).

### Execution Commands
```powershell
# 1. Build Solution & Performance Runner in Release
dotnet build PaymentGateway.sln -c Release
dotnet build perf/PaymentGateway.PerformanceTests/PaymentGateway.PerformanceTests.csproj -c Release --no-restore

# 2. Run Full Suite (Levels 1-6 + Background Workers)
dotnet run --project perf/PaymentGateway.PerformanceTests/PaymentGateway.PerformanceTests.csproj -c Release --no-build -- --profile all --label optimized

# 3. Run Specific Level with Custom Concurrency / Duration
dotnet run --project perf/PaymentGateway.PerformanceTests/PaymentGateway.PerformanceTests.csproj -c Release --no-build -- --profile load --concurrency 24 --duration-sec 20 --label custom
```

Machine-readable JSON reports are written to `perf/results/<label>-report.json` (excluded from Git via `.gitignore`).

---

## 3. Baseline Bottlenecks Identified & Applied Optimizations

1. **Per-Request 100k-Iteration PBKDF2 Auth + Multi-Query Lookup (`ApiCredentialService.cs`):**
   - *Baseline symptom:* Merchant API calls ran synchronous `100,000`-iteration `PBKDF2-HMAC-SHA512` on every HTTP request plus separate `ApiCredentials`, `Merchants`, and tracked `LastUsedAtUtc` saves (`14.17 RPS`, `Mean = 1,106.4ms` at 16 VUs vs `319.2 RPS`, `Mean = 11.7ms` on JWT endpoints).
   - *Optimization:* Combined credential + merchant verification into a single `AsNoTracking()` SQL projection, added a bounded (`2048` entries, `30s` TTL) process-ephemeral HMAC-SHA256 verification cache (`ApiCredentialVerificationCache`), and switched `LastUsedAtUtc` updates to `ExecuteUpdateAsync`. Live SQL checks for `RevokedAtUtc`, `ExpiresAtUtc`, `MerchantStatus`, and `KeyHash` still execute on every request so revocation takes effect immediately (`ApiCredentialAuth_AfterRevocation_ShouldRejectImmediatelyDespiteCache`).
2. **Duplicate Analytics Scans (`AdminDashboardService.GetAnalyticsAsync`):**
   - *Baseline symptom:* `Payments` was scanned 3 separate times per analytics request (`paymentCurrencies`, `dailyPaymentsRaw`, `statusDistributionRaw`).
   - *Optimization:* Consolidated into one SQL `GroupBy(Year, Month, Day, Currency, Status)` projection deriving daily totals, status distribution, and unfiltered currency list in memory.
3. **Outbox Per-Message DB Roundtrips (`OutboxProcessor.cs`):**
   - *Baseline symptom:* Resolved merchant IDs, webhook endpoints, existing deliveries, and `SaveChangesAsync()` individually inside the `foreach` loop (`50.95 jobs/sec`).
   - *Optimization:* Bulk-resolved payment/refund merchant IDs, active webhook endpoints, and existing deliveries once per batch, committing processed messages in a single `SaveChangesAsync()` (with per-message fallback on rare `DbUpdateException` races).
4. **Reconciliation Query Timeout & Missing Indexes (`ReconciliationProcessor.cs`, `PaymentConfiguration.cs`, `PaymentAttemptConfiguration.cs`):**
   - *Baseline symptom:* `ReconciliationProcessor.ReconcilePaymentsAsync` hit `15s` SQL command timeout in baseline run #2 (`task-5170`) due to correlated `Attempts.Any(Status == Unknown)` + `.Include(Attempts)` without leading `Status` / `(PaymentId, Status)` indexes.
   - *Optimization:* Added migration `20261217054428_Phase723PerformanceIndexes` (`IX_Payments_Status_CreatedAtUtc`, `IX_Payments_MerchantId_CreatedAtUtc`, `IX_PaymentAttempts_PaymentId_Status`), separated `Unknown` attempt ID pre-query with `.AsSplitQuery()`, and batched `Merchant.PublicId` lookup.
5. **Frontend Code Splitting & Table/Chart Memoization:**
   - Lazy-loaded `DashboardPage` in `AppRoutes.tsx` and wrapped `DashboardCharts`, `DashboardKpiGrid`, and `PaymentsTable` in `React.memo`. Entry JS chunk shrunk from `302.91 kB` (`89.69 kB` gzip) to `265.45 kB` (`80.25 kB` gzip), isolating `DashboardPage` (`20.95 kB`) and `charts-vendor` (`489.06 kB`) away from unauthenticated routes.

---

## 4. Measured Before vs. After Results (Local Developer Machine)

*Note: All numbers below are measured directly on local hardware (4 logical cores, SQL Server 2022 Developer Edition, `MockPaymentProvider`). Proposed targets in column 5 are operational SLA goals, distinct from measured values.*

### API Load & Stress Comparison

| Level / Scenario | Baseline Measured | Optimized Measured (`task-5308`) | Improvement | Proposed Production Target (SLA Goal) |
|---|---|---|---|---|
| **L1 Baseline — Auth (`2` VUs)** | `8.67 RPS`, Mean `224.1ms`, P95 `1,053.7ms` | `7.7 RPS`, Mean `250.8ms`, P95 `1,012.7ms` | Cold PBKDF2 warmup (`-3.9%` P95) | Mean `< 150ms`, P95 `< 400ms` (excl. PBKDF2 logins) |
| **L1 Baseline — Payments (`2` VUs)** | `1.0 RPS`, Mean `1,927.5ms`, P95 `4,218.9ms` | `1.7 RPS`, Mean `1,186.8ms`, P95 `3,943.7ms` | **+70% RPS**, **-38.4% Mean** | Warm Mean `< 100ms`, P95 `< 250ms` |
| **L2 Load — Payments (`16` VUs)** | `14.17 RPS`, Mean `1,106.4ms`, P95 `2,936.8ms` | `61.8 RPS`, Mean `252.3ms`, P95 `519.4ms` | **4.36x RPS**, **-82.3% P95** | P95 `< 300ms`, `0` 5xx |
| **L2 Load — Auth JWT/RBAC** | `10.33 RPS`, Mean `188.9ms` | `15.3 RPS`, Mean `128.1ms`, P95 `292.1ms` | **+48.1% RPS**, **-32.2% Mean** | P95 `< 100ms`, `0` 5xx |
| **L2 Load — Merchants (`2+` VUs)** | `4.42 RPS`, Mean `445.8ms`, P95 `738.8ms` | `7.1 RPS`, Mean `275.9ms`, P95 `855.9ms` | **+60.6% RPS**, **-38.1% Mean** | P95 `< 300ms`, `0` 5xx |
| **L2 Load — Webhooks** | `2.25 RPS`, Mean `872.7ms`, P95 `1,670.1ms` | `3.4 RPS`, Mean `576.0ms`, P95 `1,616.2ms` | **+51.1% RPS**, **-34.0% Mean** | P95 `< 350ms`, `0` 5xx |
| **L2 Load — Dashboard Analytics** | `1.08 RPS`, Mean `1,836.6ms`, P95 `2,672.6ms` | `1.4 RPS`, Mean `1,389.3ms`, P95 `3,274.3ms` | **+29.6% RPS**, **-24.4% Mean** | P95 `< 500ms` |
| **L3 Stress (`10→30→60` VUs)** | `19.53 RPS`, Mean `1,821.9ms`, P95 `5,468.2ms` | `108.3 RPS`, Mean `301.4ms`, P95 `756.1ms` | **5.55x RPS**, **-86.2% P95** | Sustain `>= 100 RPS` on 4 cores with `0` 5xx |
| **L4 Spike (`5→60→5` VUs)** | `24.33 RPS`, Mean `996.2ms`, P95 `3,072.0ms` | `110.5 RPS`, Mean `200.3ms`, P95 `691.6ms` | **4.54x RPS**, **-77.5% P95** | P95 `< 600ms`, `0` 5xx during 12x surge |
| **L5 Endurance (`20` VUs, `20s`)** | `28.6→27.2 RPS`, Mean `680.8→728.5ms` | `135.2→148.3 RPS`, Mean `142.8→130.7ms` (`-8.46%` drift) | **5.1x RPS**, negative memory delta (`-5.98 MB`) | Memory drift `<= 10%`, P95 drift `< 15%` |
| **L6 Recovery (`40` burst → `4` VUs)** | `15` HTTP `429`, `0` `5xx` → `319.2 RPS`, P95 `28.2ms` | `15` HTTP `429`, `0` `5xx` → `174.0 RPS`, P95 `46.3ms` | Clean rate-limit recovery (`0` `5xx`) | `0` `5xx` on burst & full recovery `< 50ms` |

*System resource snapshot (Latest Optimized full suite): Avg API CPU `25.42%`, Peak API WorkingSet `290.82 MB`, Final WorkingSet `219.09 MB`, Peak SQL connections `55`, `0` timeouts, `0` HTTP `5xx` across all runs.*

### Background Worker Throughput Comparison

| Worker | Baseline Measured | Optimized Measured (`task-5308`) | Improvement | Proposed Target |
|---|---|---|---|---|
| **OutboxProcessor** | `50.95 jobs/sec` (`19.6ms/job`) | `266.0 jobs/sec` (`3.8ms/job`, `2,773` jobs, `0` backlog) | **5.2x faster** | `>= 300 jobs/sec` |
| **WebhookDeliveryProcessor** | `47.22 jobs/sec` (`21.2ms/job`) | `30.5 jobs/sec` (`32.8ms/job`, `3` retries on `503`, `0` dead) | Verified retry stability | `>= 50 jobs/sec` |
| **ReconciliationProcessor** | Timed out (`>15,000ms` SQL timeout in run #2) | `36.3 jobs/sec` (`27.6ms/job`, `80` jobs, `0` backlog) | Eliminated timeout | `>= 30 jobs/sec`, `0` timeouts |

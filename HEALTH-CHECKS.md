# Health Checks Reference

## 1. Public Liveness & Readiness Endpoints

| Route | Auth | Purpose | Response Codes |
|---|---|---|---|
| `GET /health/live` | Anonymous | Lightweight API process liveness check (`self` tag `live`; no database queries) | `200 OK` (`Healthy`/`Degraded`), `503 Service Unavailable` (`Unhealthy`) |
| `GET /health/ready` | Anonymous | API + SQL Server readiness check (`sqlserver` tag `ready`); sanitizes unhealthy descriptions publicly so internal exceptions/connection strings never leak | `200 OK` (`Healthy`), `503 Service Unavailable` (`Degraded`/`Unhealthy`) |
| `GET /api/v1/system/info` | Anonymous | Service name, version, environment, .NET runtime, and correlation ID | `200 OK` |

Optional live PSP integrations (such as Razorpay when `Providers:Razorpay:Enabled = false`) do **not** block `/health/ready`, because `MockPaymentProvider` keeps local/staging orchestration operational cleanly.

## 2. Detailed Admin Diagnostic Health Endpoints

Protected with `AdminScheme` + `AdminRead` policy (`SuperAdmin`, `Admin`, `Support`, `ReadOnly`):

| Route | Purpose |
|---|---|
| `GET /api/v1/admin/observability/health` | Detailed dependency report covering `api-liveness`, `sqlserver` (measured DB round-trip), `background-workers`, `outbox-processing`, `webhook-processing`, and `payment-provider` |
| `GET /api/v1/admin/observability/summary` | Full platform observability payload including API HTTP stats, latency (`avg`, `p95`, `max`), SQL diagnostics, worker cycle counters/durations, and 24h log severities |
| `GET /api/v1/admin/workers/health` | Per-worker heartbeat status (`Healthy`, `Degraded`, `Stale`, `Unhealthy`, `Unavailable`), cycle counts, last/avg durations, and backlog counts |

## 3. Background Worker Container Probe (`PaymentGateway.Worker`)

- `WorkerHealthReporter` updates `WorkerHeartbeats` in SQL Server and atomically writes `%TEMP%/pg-worker-health.json` (in Linux containers `/tmp/pg-worker-health.json`).
- `docker-compose.yml` checks container health by confirming process `PaymentGateway.Worker.dll`, freshness of `/tmp/pg-worker-health.json` (`< 2 min`), and `"healthy":true`.

## 4. Verification Commands (Local)

```powershell
Invoke-RestMethod http://localhost:5085/health/live
Invoke-RestMethod http://localhost:5085/health/ready
Invoke-RestMethod http://localhost:5085/api/v1/system/info
```

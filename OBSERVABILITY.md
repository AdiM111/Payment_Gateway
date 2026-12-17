# Enterprise Observability Architecture

This project implements local-first, vendor-neutral observability across **PaymentGateway.API**, **PaymentGateway.Worker**, **SQL Server 2022**, and **PaymentGateway.Frontend**.

## 1. Architecture Overview

| Signal | Backend Implementation | Frontend / Local Stack |
|---|---|---|
| **Structured Logs** | Serilog (`SerilogSetup.cs`) + `SensitiveDataDestructuringPolicy` + `DiagnosticSanitizer` + `SanitizingApplicationLogSink` -> bounded `ApplicationLogStore` + rotating NDJSON files | `errorMonitor.ts` bounded browser ring buffer |
| **Correlation IDs** | `CorrelationIdMiddleware` (`X-Correlation-Id` validated `^[a-zA-Z0-9._-]+$`, max 64 chars) -> Serilog `LogContext`, `HttpContext.TraceIdentifier`, `Activity` tags/baggage, `OutboxMessage`, `AuditEntry`, and outbound `CorrelationIdDelegatingHandler` | `axiosInstance.ts` generates per-request `X-Correlation-Id` and surfaces `correlationId` in `ApiError`, `ErrorBanner`, and `ErrorBoundary` |
| **Metrics** | `ApiMetricsTracker` (`PaymentGateway.Http` Meter + `ApiPerformanceMiddleware`), `GatewayMetrics` (`PaymentGateway` Meter), `DatabaseDiagnosticsTracker` + `ObservabilityDbCommandInterceptor`, OpenTelemetry Runtime & HTTP metrics | Admin UI **System & Worker Monitoring** (`/admin/logs`) reads `GET /api/v1/admin/observability/summary` |
| **Distributed Tracing** | OpenTelemetry `PaymentGateway` `ActivitySource`, `Microsoft.EntityFrameworkCore` trace source, ASP.NET Core instrumentation (excluding `/health/*`), HttpClient instrumentation (query strings stripped), Worker cycle spans, optional OTLP exporter (`Observability:OtlpEndpoint`) | Optional local `otel-collector` + Prometheus + Grafana via `docker-compose.monitoring.yml` |
| **Health Checks** | Public `/health/live`, `/health/ready` (minimal safe payload) + Admin-only `GET /api/v1/admin/observability/health` & `GET /api/v1/admin/workers/health` | `useApiHealth` hook + `SystemMonitoringPage.tsx` |

## 2. Admin Observability Endpoints

All `/api/v1/admin/*` endpoints require `AdminJwt` (or Development/Testing `AdminProvisioning` key) with `AdminRead` policy (`SuperAdmin`, `Admin`, `Support`, `ReadOnly`):

- `GET /api/v1/admin/observability/summary` — Combined dependency health, low-cardinality API HTTP metrics & endpoint breakdown, SQL query latency stats, Outbox & Webhook delivery counters, ProviderEvent stats, background worker heartbeats, and 24h Error/Warning counts.
- `GET /api/v1/admin/observability/health` — Detailed dependency readiness across `api-liveness`, `sqlserver`, `background-workers`, `outbox-processing`, `webhook-processing`, and `payment-provider`.
- `GET /api/v1/admin/observability/logs` — Paginated (`pageSize`, `cursor`) sanitized server logs with filters for `level`, `correlationId`, `search`, `fromUtc`, `toUtc`, and `sortDirection`.
- `GET /api/v1/admin/workers/health` — Live worker heartbeat status, cycle counts, cycle duration, and backlog telemetry for `OutboxWorker`, `WebhookDeliveryWorker`, and `ReconciliationWorker`.

## 3. Security & Performance Guardrails

- No raw payment payloads, PAN/CVV, passwords, JWTs, API keys, webhook secrets, MFA secrets, recovery codes, or SQL passwords are logged or placed into OpenTelemetry span tags.
- Endpoint metric buckets are capped at `256` low-cardinality ASP.NET Core `RoutePattern` templates (`Method + RouteTemplate`), never raw GUID/entity paths or query strings.
- Logging and metrics run asynchronously/in-memory with bounded buffers (`Observability:MaxBufferedLogEntries`, default `1000`) so telemetry never blocks or duplicates financial operations.

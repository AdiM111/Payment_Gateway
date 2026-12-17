# Logging Architecture, Retention & Sensitive Data Redaction

## 1. Structured Logging Pipeline

Both `PaymentGateway.API` and `PaymentGateway.Worker` share `SerilogSetup.ConfigureGatewaySerilog` (`src/PaymentGateway.Infrastructure/Logging/SerilogSetup.cs`):

- **Enrichers:** `FromLogContext()` (including `CorrelationId`), `Application` (`PaymentGateway.API` or `PaymentGateway.Worker`), and `Environment` (`Development`, `Staging`, `Production`, `Testing`).
- **Timestamps:** UTC ISO-8601 (`@t` in `CompactJsonFormatter` NDJSON files and UTC `ToUniversalTime()` in `ApplicationLogStore`).
- **Format:**
  - Development console uses readable timestamped structured templates (`[{Timestamp} {Level}] [{CorrelationId}] ...`).
  - Staging / Production (`Observability:EnableConsoleJsonFormatting = true`) emits `CompactJsonFormatter` single-line JSON to stdout.
  - Local file sink writes `CompactJsonFormatter` NDJSON when `Observability:EnableFileLogging = true` (outside `Testing`).
- **Application vs. Audit Log Separation:**
  - **Application logs:** Ephemeral operational/diagnostic events routed to console, rolling `logs/api-*.ndjson` and `logs/worker-*.ndjson`, and bounded in-memory `ApplicationLogStore`.
  - **Audit logs:** Append-only immutable financial & security `AuditEntries` persisted in SQL Server and inspected read-only via `GET /api/v1/admin/audit-logs`.

## 2. Log Locations, Rotation & Retention Configuration

Configured under `Observability` and `Serilog` in `src/PaymentGateway.API/appsettings*.json` and `src/PaymentGateway.Worker/appsettings.json`:

| Setting | Default | Purpose |
|---|---|---|
| `Observability:LogDirectory` | `logs` | Directory (`./logs/`) holding rolling `api-YYYYMMDD.ndjson` and `worker-YYYYMMDD.ndjson` |
| `Observability:LogFileSizeLimitBytes` | `10485760` (10 MiB) | Rolls file immediately upon reaching 10 MiB (`rollOnFileSizeLimit: true`) |
| `Observability:LogRetentionDays` | `14` | Retains up to 14 rotated files (`retainedFileCountLimit`) |
| `Observability:MaxBufferedLogEntries` | `1000` (API) / `500` (Worker) | In-memory bounded ring buffer capacity |
| `Serilog:MinimumLevel:Default` | `Debug` (Dev) / `Information` (Staging/Prod) | Base minimum log level |

`logs/` and `*.log` are excluded in `.gitignore` and `.dockerignore`. If a container filesystem is read-only (`read_only: true`), file sink initialization fails safely and logging continues seamlessly to stdout and the bounded in-memory store.

## 3. Correlation ID Propagation

- Incoming HTTP `X-Correlation-Id` is validated in `CorrelationIdMiddleware` against `^[a-zA-Z0-9._-]+$` (max 64 chars); invalid or missing headers receive a fresh 32-char `Guid("N")`.
- Returned in response header `X-Correlation-Id` and RFC 7807 `ProblemDetails.extensions.correlationId`.
- Propagated into Serilog `LogContext`, OpenTelemetry `Activity` tag/baggage (`correlation.id`), `OutboxMessage`, `AuditEntry`, background worker cycles (`OutboxWorker`, `WebhookDeliveryWorker`, `ReconciliationWorker`, `GatewayFoundationWorker`), and outbound HTTP calls via `CorrelationIdDelegatingHandler`.

## 4. Sensitive Data Redaction

Redaction is enforced in three defense-in-depth layers:
1. **`SensitiveDataDestructuringPolicy`:** Masks sensitive properties (`password`, `passwordHash`, `passwordSalt`, `resetToken`, `accessToken`, `refreshToken`, `apiKey`, `plaintextApiKey`, `signingKey`, `webhookSecret`, `razorpayKeySecret`, `sendGridApiKey`, `mfaEncryptionKey`, `totpCode`, `recoveryCodes`, `cvv`, `cardNumber`, `pan`, `pin`, etc.) with `[REDACTED]`.
2. **`DiagnosticSanitizer`:** Scrubs API secrets (`pg_live_*.*`, `pg_test_*.*`), Razorpay keys (`rzp_*`), SendGrid keys (`SG.*`), webhook secrets (`whsec_*`), JWTs (`eyJ...`), `Bearer` tokens, `otpauth://` URIs, SQL `Password=`/`Pwd=`, HTTP basic credentials, key-value secrets, and 13–19 digit PAN sequences, and strips multi-line stack traces.
3. **`GlobalExceptionMiddleware` & `ObservabilityDbCommandInterceptor`:** Maps `DbUpdateException`, `DbException`, `DbUpdateConcurrencyException`, `BadHttpRequestException`, `TimeoutException`, and unexpected exceptions to safe `ProblemDetails` without exposing raw connection strings, SQL parameter literals, or stack traces.

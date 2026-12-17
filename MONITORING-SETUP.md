# Local Monitoring & Observability Setup Guide

## 1. Built-In Local Observability (No Docker Required)

The API, Worker, SQL Server diagnostics, and React **System & Worker Monitoring** dashboard work completely out of the box locally without any external monitoring tools:

1. Apply database migrations (including `Phase720ObservabilityWorkerTelemetry`):
   ```powershell
   dotnet ef database update --project src/PaymentGateway.Infrastructure --startup-project src/PaymentGateway.API
   ```
2. Start backend API, Worker, and Frontend dev server:
   ```powershell
   dotnet run --project src/PaymentGateway.API --launch-profile http
   dotnet run --project src/PaymentGateway.Worker
   npm --prefix PaymentGateway.Frontend run dev -- --host localhost
   ```
3. Sign in at `http://localhost:5173` as an Admin (`admin@paymentgateway.local` in `Development`) and open **Logs & Monitoring** (`/admin/logs`).
4. Structured rolling NDJSON application logs are written to `./logs/api-YYYYMMDD.ndjson` and `./logs/worker-YYYYMMDD.ndjson` (10 MiB max size, 14-day retention).

## 2. Optional Local Docker OpenTelemetry + Prometheus + Grafana Stack

For local OTLP metric/trace inspection using containers (`docker-compose.monitoring.yml` + `observability/`):

1. Configure `.env` from `.env.docker.example`, including:
   ```dotenv
   GRAFANA_PORT=3001
   GRAFANA_ADMIN_USER=localadmin
   GRAFANA_ADMIN_PASSWORD=<strong-local-password>
   ```
2. Start the full local containerized stack + monitoring overlay:
   ```powershell
   docker compose -f docker-compose.yml -f docker-compose.monitoring.yml up -d
   ```
3. Access local UIs (strictly bound to `127.0.0.1`, never exposed publicly):
   - **Frontend & Gateway:** `http://localhost:3000`
   - **Prometheus:** `http://127.0.0.1:9090`
   - **Grafana:** `http://127.0.0.1:3001` (pre-provisioned dashboard: *PaymentGateway Local Observability Overview*)
4. Stop cleanly:
   ```powershell
   docker compose -f docker-compose.yml -f docker-compose.monitoring.yml down
   ```

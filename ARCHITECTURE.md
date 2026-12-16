# Architecture Guide

## 1. Clean Architecture Layering

```text
PaymentGateway.Domain          --> Zero external framework dependencies
PaymentGateway.Application     --> References Domain; defines ports, DTOs, FluentValidation rules
PaymentGateway.Infrastructure  --> Implements Application ports (EF Core SQL Server, Providers, Security, Webhooks)
PaymentGateway.API             --> HTTP composition root (Controllers, Auth handlers, Middleware, RateLimiter)
PaymentGateway.Worker          --> Independent background host executing OutboxWorker, WebhookDeliveryWorker, ReconciliationWorker
```

## 2. Core Payment & Refund Lifecycles

- **Payments:** `Created` -> `RequiresAction` / `Processing` / `Authorized` -> `Captured` -> `PartiallyRefunded` -> `Refunded` (or terminal `Failed` / `Cancelled`). Enforced inside `Payment` domain aggregate with `RowVersion` optimistic concurrency.
- **Refunds:** Separate `Refund` aggregate (`Created`, `Pending`, `Processing`, `Succeeded`, `Failed`, `Cancelled`). Reserving refundable balance checks `Payment.CapturedMinorUnits - Payment.RefundedMinorUnits - PendingRefundSum`. Database transactions are **never** held open across external `IPaymentProvider` calls.

## 3. Transactional Outbox, Webhooks & Reconciliation

```mermaid
flowchart LR
    API[PaymentGateway.API] -->|Atomic TX| DB[(SQL Server: Payments + OutboxMessages + AuditEntries)]
    OW[OutboxWorker] -->|Claims Batch| DB
    OW -->|Creates| WD[(WebhookDeliveries)]
    WDW[WebhookDeliveryWorker] -->|HMAC-SHA256 + SSRF Check| M[Merchant Endpoint]
    PSP[Provider Webhook] -->|Signed POST| WH[WebhooksController]
    WH -->|Deduplicate ProviderEvent| DB
    RW[ReconciliationWorker] -->|Polls Stale Processing/Unknown| PSPQ[IPaymentProvider]
    RW -->|Updates Domain State + Heartbeat| DB
```

- **Idempotency:** `POST /api/v1/payments`, `capture`, and `refunds` require `Idempotency-Key`, enforced by unique `(MerchantId, KeyHash)` in `IdempotencyRecords`. Same payload replays stored response; mismatched payload returns `409 Conflict`.
- **Worker Health:** Each worker persists real cycle outcomes (`Healthy`, `Degraded`, `Unhealthy`, timestamps, sanitized errors) into `WorkerHeartbeats`. If no fresh heartbeat exists (`3 x PollIntervalSeconds`, min `60s`), `GET /api/v1/admin/workers/health` truthfully reports `Unavailable` or `Stale`.

# Razorpay Sandbox Integration & Architecture Guide

> **Scope Notice:** Implemented for **Razorpay Sandbox (`Mode = Sandbox`, `rzp_test_*` keys)** using the official Razorpay REST API v1 and Checkout SDK (`https://checkout.razorpay.com/v1/checkout.js`). Live-money processing (`Mode = Live`) is explicitly blocked by `RazorpayConfigValidator` in this release.

---

## 1. Domain-to-Razorpay Lifecycle Mapping

| Gateway Operation / State | Official Razorpay Endpoint / Mechanism | Stored Provider References | Resulting Gateway Status |
|---|---|---|---|
| `CreatePayment` (`POST /api/v1/payments`) | `POST /v1/orders` (Basic Auth: `KeyId:KeySecret`) | `ProviderOrderId = order_...`, `ProviderReference = order_...` | `RequiresAction` (returns non-secret `checkout` payload) |
| Customer Checkout UI | Official `https://checkout.razorpay.com/v1/checkout.js` initialized with `key = KeyId`, `order_id`, `amount`, `currency` | — | Browser waits; frontend never marks payment settled |
| `VerifyPayment` (`POST /api/v1/payments/{id}/verify`) | Server-side `HMAC-SHA256(order_id + "|" + payment_id, KeySecret)` + `FixedTimeEquals` + authoritative `GET /v1/payments/{id}` | `ProviderOrderId = order_...`, `ProviderReference = pay_...` | `Authorized`, `Captured`, `Processing`, or `Failed` |
| `CapturePayment` (`POST /api/v1/payments/{id}/capture`) | `POST /v1/payments/{id}/capture` (`{ amount, currency }`) | `ProviderReference = pay_...` | `Captured` (partial capture disabled) |
| `CancelPayment` (`POST /api/v1/payments/{id}/cancel`) | Pre-checks `GET /v1/orders/{order_id}/payments` or `GET /v1/payments/{id}` before local cancellation | Preserves `order_...` / `pay_...` | `Cancelled` (blocked `422` if Razorpay reports paid) |
| Inbound Webhooks (`POST /api/v1/webhooks/razorpay`) | Raw-body `HMAC-SHA256` verification via `X-Razorpay-Signature` header + `X-Razorpay-Event-Id` inbox deduplication | Matches `ProviderReference` OR `ProviderOrderId` | Syncs `payment.authorized`, `payment.captured`, `order.paid`, `payment.failed`, `refund.created`, `refund.processed`, `refund.failed` |
| `CreateRefund` (`POST /api/v1/payments/{id}/refunds`) | `POST /v1/payments/{id}/refund` (`{ amount, speed: "normal", receipt, notes }`) | `Refund.ProviderReference = rfnd_...` | `Pending` (on `"pending"`/`"created"`) or `Succeeded` (on `"processed"`) |
| `ReconcilePending` (`ReconciliationProcessor`) | Bounded safe GET retries on `GET /v1/payments/{id}`, `GET /v1/orders/{id}/payments`, `GET /v1/refunds/{id}` | Syncs authoritative status after timeout/unknown/pending | Converges stale `Processing` / `Pending` records |

---

## 2. Sandbox Configuration

Never commit `KeySecret` or `WebhookSecret` to appsettings or source control. Inject via `.NET User Secrets` (Development) or Secret Manager / Environment Variables:

```powershell
dotnet user-secrets set "Providers:Razorpay:Enabled" "true" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:Mode" "Sandbox" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:KeyId" "rzp_test_<your_sandbox_key_id>" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:KeySecret" "<your_sandbox_key_secret>" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:WebhookSecret" "<your_sandbox_webhook_secret>" --project src/PaymentGateway.API
```

Apply the additive migration (`Phase713RazorpayIntegration`) before starting with Razorpay merchants:

```powershell
dotnet ef database update --project src/PaymentGateway.Infrastructure --startup-project src/PaymentGateway.API
```

Provision a Sandbox merchant with `DefaultProvider = "razorpay"` (and `"INR"` in `AllowedCurrencies`). Existing `"mock"` merchants remain routed to `MockPaymentProvider`.

---

## 3. Webhook Setup (Razorpay Dashboard)

1. Point your Razorpay Sandbox Webhook URL to `https://<your-gateway-host>/api/v1/webhooks/razorpay`.
2. Subscribe only to supported events: `payment.authorized`, `payment.captured`, `order.paid`, `payment.failed`, `refund.created`, `refund.processed`, `refund.failed`.
3. Configure the exact matching `Providers:Razorpay:WebhookSecret` in API secrets so `RazorpayWebhookHandler` verifies `X-Razorpay-Signature` over exact raw UTF-8 payload bytes before inserting into `ProviderEvents`.

---

## 4. Resilience, Retries & Error Handling

- **Mutating POST calls (`orders`, `capture`, `refund`):** Never blindly retried on timeout or HTTP 5xx to avoid duplicate financial actions; mapped to `Timeout` / `Unknown` (`Processing`) for background reconciliation or webhook resolution.
- **Safe Idempotent GET reads (`GET payments/{id}`, `GET orders/{id}/payments`, `GET refunds/{id}`):** Bounded retries (`MaxSafeGetRetries`, default `2`) with jittered exponential backoff and HTTP `429 Retry-After` support.
- **Security Controls:** `KeySecret` and `WebhookSecret` never leave the backend (`DiagnosticSanitizer` redacts `rzp_test_*` / `rzp_live_*`, `SensitiveDataDestructuringPolicy` redacts signature/secret properties, and `Checkout` DTO exposes strictly public `KeyId`).

---

## 5. Known Limitations

- Live-money `Mode = "Live"` is intentionally rejected at startup validation (`RazorpayConfigValidator`).
- Partial capture (`POST /v1/payments/{id}/capture` below full authorized amount) is disabled for Razorpay (`SupportsPartialCapture = false`).
- External live Razorpay Sandbox execution requires providing valid external `rzp_test_*` Sandbox credentials (automated test suites validate the integration deterministically via HTTP mocks against real SQL Server).

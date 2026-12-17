# Phase 7.27 — Payment Certification & Sandbox Verification

## 1. Certification Scope & Safety Guardrails
- **Certified Providers (Local / Sandbox Mode Only):**
  1. `mock` (`MockPaymentProvider` + `MockProviderWebhookHandler`) — Deterministic synthetic provider for local dev, E2E, and load verification.
  2. `razorpay` (`RazorpayPaymentProvider` + `RazorpayWebhookHandler`) — Razorpay Sandbox integration (`Mode = Sandbox`, `rzp_test_*` keys).
- **Live-Money Guardrail:** `RazorpayConfigValidator` explicitly rejects `Providers:Razorpay:Mode = "Live"` at startup and validation time until live operational rollout is separately authorized. Zero live transactions or live credentials are used anywhere in automated tests.

---

## 2. Automated Certification Matrix (`PaymentCertificationTests` & `RazorpayIntegrationTests`)

| Test Vector | Currency / Provider | Verified Behavior | Automated Test |
|---|---|---|---|
| **Zero-Decimal Minor Units** | `JPY` (`Exponent = 0`, `mock`) | `1200` minor units captured; `450` partial refund; net settled ledger `= 750` | `PaymentCertificationTests.Certification_MultiCurrencyExponentsAndFinancialIntegrityReport_ShouldReconcileToExactMinorUnits` |
| **Two-Decimal Minor Units** | `USD`, `INR` (`Exponent = 2`, `mock`/`razorpay`) | `5000` cents captured; `1250` partial refund; net settled ledger `= 3750` | Same & `RazorpayIntegrationTests` |
| **Three-Decimal Minor Units** | `KWD` (`Exponent = 3`, `mock`) | `15750` fils (`15.750 KWD`) captured; `5750` partial refund; net settled ledger `= 10000` | Same |
| **Raw Card Metadata Prohibition** | `pan`, `card_number`, `cvv`, `expiry`, `trackdata` | Rejected on both `POST /api/v1/payments` and `POST /api/v1/payments/{id}/refunds` with HTTP `400` | `PaymentCertificationTests.Compliance_RawCardholderDataInPaymentAndRefundMetadata_ShouldBeRejectedWith400` |
| **Idempotency Replay & Payload Conflict** | `Idempotency-Key` under 20x concurrency | Produces 1 payment record, HTTP `201/200/409`, `0` 5xx errors; mismatched payload rejected `409` | `ConcurrencyAndLoadConsistencyTests` & `PaymentProcessingIntegrationTests` |
| **Concurrent Partial Refund Cap** | 15x concurrent `1000` refunds against `5000` captured | Exactly `5` succeed; `RefundedMinorUnits == 5000`, status `Refunded`, zero over-refunding | `ConcurrencyAndLoadConsistencyTests.RefundCreate_ConcurrentPartialRefunds_ShouldPreventOverRefunding` |
| **Razorpay Order → Checkout Verify** | `razorpay` (`INR`) | Order creation returns `RequiresAction` + public `PublishableKeyId` (`rzp_test_*`); secrets withheld | `PaymentCertificationTests` & `RazorpayIntegrationTests` |
| **Tampered Checkout Signature** | `razorpay` (`POST /payments/{id}/verify`) | Invalid `HMAC-SHA256(order_id \| payment_id, KeySecret)` rejected with HTTP `422` | `PaymentCertificationTests.Certification_RazorpaySandboxTamperAndLiveGuard_ShouldRejectUnsafeOperations` |
| **Tampered Inbound Webhook** | `mock` / `razorpay` (`POST /webhooks/{provider}`) | Invalid `X-Mock-Signature` / `X-Razorpay-Signature` rejected with HTTP `401` | `PaymentCertificationTests`, `WebhooksIntegrationTests` |
| **Duplicate Webhook Deduplication** | 15x concurrent identical `EventId` | Stored once in `ProviderEvents`; zero duplicate financial transitions | `ConcurrencyAndLoadConsistencyTests.ProviderWebhook_DuplicateEventIdUnderConcurrency_ShouldDeduplicateSafely` |
| **Live Mode Startup Block** | `Providers:Razorpay:Mode = "Live"` | Rejected deterministically by `RazorpayConfigValidator.Validate` | `PaymentCertificationTests` |
| **Ledger Invariant Verification** | `GET /api/v1/admin/financial-controls/integrity` | `IsBalanced == true`, `0` amount/refund/status anomalies; `401` for anonymous/merchant callers | `PaymentCertificationTests` |

---

## 3. External Sandbox Live-Network Prerequisite
Automated test suites deterministically validate Razorpay HTTP contracts via `HttpMessageHandler` stubs and real SQL Server persistence. Before executing live Sandbox API calls against Razorpay servers (`https://api.razorpay.com/v1/`), operators must configure external `rzp_test_*` keys via `.NET User Secrets`:
```powershell
dotnet user-secrets set "Providers:Razorpay:Enabled" "true" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:Mode" "Sandbox" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:KeyId" "rzp_test_<sandbox_key_id>" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:KeySecret" "<sandbox_key_secret>" --project src/PaymentGateway.API
dotnet user-secrets set "Providers:Razorpay:WebhookSecret" "<sandbox_webhook_secret>" --project src/PaymentGateway.API
```

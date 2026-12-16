using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Providers;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class RazorpayProviderTests
{
    private const string TestKeyId = "rzp_test_sandboxKey1234";
    private const string TestKeySecret = "rzp_test_super_secret_value_987";
    private const string TestWebhookSecret = "rzp_whsec_test_secret_value_456";

    [Fact]
    public async Task CreatePaymentAsync_ShouldCreateRazorpayOrderAndReturnRequiresAction()
    {
        HttpRequestMessage? capturedReq = null;
        string? capturedBody = null;

        var handler = new StubHttpHandler(async (req, _) =>
        {
            capturedReq = req;
            capturedBody = await req.Content!.ReadAsStringAsync();
            return JsonResponse(HttpStatusCode.OK, new
            {
                id = "order_RzpUnit001",
                status = "created",
                amount = 50000,
                currency = "INR"
            });
        });

        var provider = CreateProvider(handler);
        var result = await provider.CreatePaymentAsync(new ProviderCreatePaymentRequest(
            "pay_gw_1",
            50000,
            "INR",
            "pay_gw_1:create:1",
            "ORD-1001",
            "Order 1001",
            null,
            false,
            new Dictionary<string, string> { ["customerTier"] = "gold" }));

        Assert.Equal("razorpay", result.ProviderName);
        Assert.Equal(ProviderOutcomeKind.RequiresAction, result.Outcome);
        Assert.Equal("order_RzpUnit001", result.ProviderReference);
        Assert.Equal("order_RzpUnit001", result.ProviderOrderId);
        Assert.False(result.IsSimulated);

        Assert.NotNull(capturedReq);
        Assert.Equal(HttpMethod.Post, capturedReq!.Method);
        Assert.EndsWith("/orders", capturedReq.RequestUri!.AbsolutePath);
        Assert.Equal("Basic", capturedReq.Headers.Authorization!.Scheme);
        Assert.Contains("\"amount\":50000", capturedBody);
        Assert.Contains("\"currency\":\"INR\"", capturedBody);
    }

    [Fact]
    public async Task VerifyPaymentAsync_WithValidSignatureAndAuthorizedEntity_ShouldSucceed()
    {
        var orderId = "order_RzpVerify1";
        var paymentId = "pay_RzpVerify1";
        var sig = ComputeCheckoutSignature(orderId, paymentId, TestKeySecret);

        var handler = new StubHttpHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, new
            {
                id = paymentId,
                order_id = orderId,
                amount = 25000,
                currency = "INR",
                status = "authorized",
                captured = false
            })));

        var provider = CreateProvider(handler);
        var result = await provider.VerifyPaymentAsync(new ProviderVerifyPaymentRequest(
            "pay_gw_v1",
            25000,
            "INR",
            orderId,
            orderId,
            paymentId,
            sig));

        Assert.Equal(ProviderOutcomeKind.Authorized, result.Outcome);
        Assert.Equal(paymentId, result.ProviderReference);
        Assert.Equal(orderId, result.ProviderOrderId);
        Assert.False(result.IsSimulated);
    }

    [Fact]
    public async Task VerifyPaymentAsync_WithInvalidSignatureOrOrderMismatch_ShouldRejectWithoutCallingProvider()
    {
        var callCount = 0;
        var handler = new StubHttpHandler((_, _) =>
        {
            callCount++;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { }));
        });

        var provider = CreateProvider(handler);

        var badSigResult = await provider.VerifyPaymentAsync(new ProviderVerifyPaymentRequest(
            "pay_gw_v2",
            10000,
            "INR",
            "order_A",
            "order_A",
            "pay_X",
            "deadbeef0123"));

        Assert.Equal(ProviderOutcomeKind.Failed, badSigResult.Outcome);
        Assert.Equal("signature_verification_failed", badSigResult.FailureCode);

        var wrongOrderResult = await provider.VerifyPaymentAsync(new ProviderVerifyPaymentRequest(
            "pay_gw_v2",
            10000,
            "INR",
            "order_Expected",
            "order_Tampered",
            "pay_X",
            ComputeCheckoutSignature("order_Tampered", "pay_X", TestKeySecret)));

        Assert.Equal(ProviderOutcomeKind.Failed, wrongOrderResult.Outcome);
        Assert.Equal("order_mismatch", wrongOrderResult.FailureCode);
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task CreatePaymentAsync_WithInvalidCredentials_ShouldReturnSanitizedAuthErrorWithoutSecretLeak()
    {
        var handler = new StubHttpHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.Unauthorized, new
            {
                error = new { code = "BAD_REQUEST_ERROR", description = "Authentication failed." }
            })));

        var provider = CreateProvider(handler);
        var result = await provider.CreatePaymentAsync(new ProviderCreatePaymentRequest(
            "pay_gw_auth", 5000, "INR", "k1", null, null, null, false, null));

        Assert.Equal(ProviderOutcomeKind.Failed, result.Outcome);
        Assert.Equal("provider_auth_error", result.FailureCode);
        Assert.DoesNotContain(TestKeySecret, result.FailureReason ?? string.Empty);
    }

    [Fact]
    public async Task CreatePaymentAsync_WhenTimeoutOr429Occurs_ShouldNotBlindlyRetryMutatingPost()
    {
        var timeoutCalls = 0;
        var timeoutHandler = new StubHttpHandler((_, ct) =>
        {
            timeoutCalls++;
            throw new TaskCanceledException("Simulated HTTP timeout", null, ct);
        });

        var timeoutProvider = CreateProvider(timeoutHandler);
        var timeoutResult = await timeoutProvider.CreatePaymentAsync(new ProviderCreatePaymentRequest(
            "pay_gw_to", 5000, "INR", "k_to", null, null, null, false, null));

        Assert.Equal(ProviderOutcomeKind.Timeout, timeoutResult.Outcome);
        Assert.Equal(1, timeoutCalls);

        var rateCalls = 0;
        var rateHandler = new StubHttpHandler((_, _) =>
        {
            rateCalls++;
            return Task.FromResult(JsonResponse((HttpStatusCode)429, new
            {
                error = new { code = "RATE_LIMIT", description = "Too many requests." }
            }));
        });

        var rateProvider = CreateProvider(rateHandler);
        var rateResult = await rateProvider.CreatePaymentAsync(new ProviderCreatePaymentRequest(
            "pay_gw_rl", 5000, "INR", "k_rl", null, null, null, false, null));

        Assert.Equal(ProviderOutcomeKind.Failed, rateResult.Outcome);
        Assert.Equal("provider_rate_limited", rateResult.FailureCode);
        Assert.Equal(1, rateCalls);
    }

    [Fact]
    public async Task GetPaymentStatusAsync_ShouldRetryTransient429ForSafeGetOperation()
    {
        var attempts = 0;
        var handler = new StubHttpHandler((_, _) =>
        {
            attempts++;
            if (attempts == 1)
            {
                return Task.FromResult(JsonResponse((HttpStatusCode)429, new { error = new { code = "RATE_LIMIT" } }));
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
            {
                id = "pay_SafeRetry1",
                order_id = "order_SafeRetry1",
                amount = 15000,
                currency = "INR",
                status = "captured",
                captured = true
            }));
        });

        var provider = CreateProvider(handler);
        var result = await provider.GetPaymentStatusAsync(new ProviderStatusRequest("pay_gw_sr", "pay_SafeRetry1", null));

        Assert.Equal(2, attempts);
        Assert.Equal(ProviderOutcomeKind.Captured, result.Outcome);
        Assert.Equal(15000, result.CapturedMinorUnits);
    }

    [Fact]
    public async Task CreateAndGetRefundAsync_ShouldMapPendingAndProcessedRefundsSafely()
    {
        var handler = new StubHttpHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/refund"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    id = "rfnd_Rzp001",
                    payment_id = "pay_Rzp001",
                    amount = 10000,
                    status = "pending"
                }));
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
            {
                id = "rfnd_Rzp001",
                payment_id = "pay_Rzp001",
                amount = 10000,
                status = "processed"
            }));
        });

        var provider = CreateProvider(handler);

        var createRes = await provider.CreateRefundAsync(new ProviderCreateRefundRequest(
            "ref_gw_1", "pay_gw_1", "pay_Rzp001", 10000, "INR", "ref_idem_1", "Partial refund", null, null));

        Assert.Equal(ProviderRefundOutcomeKind.Pending, createRes.Outcome);
        Assert.Equal("rfnd_Rzp001", createRes.ProviderReference);
        Assert.False(createRes.IsSimulated);

        var statusRes = await provider.GetRefundStatusAsync(new ProviderRefundStatusRequest(
            "ref_gw_1", "rfnd_Rzp001", null));

        Assert.Equal(ProviderRefundOutcomeKind.Succeeded, statusRes.Outcome);
    }

    [Fact]
    public void RazorpayWebhookHandler_ShouldVerifyRawSignatureAndRejectInvalidSignatures()
    {
        var handler = new RazorpayWebhookHandler(new StaticOptionsMonitor<RazorpayOptions>(CreateValidOptions()));

        var rawJson = """
        {
          "entity": "event",
          "event": "refund.processed",
          "created_at": 1734240000,
          "payload": {
            "refund": {
              "entity": {
                "id": "rfnd_Web1",
                "payment_id": "pay_Web1",
                "amount": 5000,
                "status": "processed"
              }
            },
            "payment": {
              "entity": {
                "id": "pay_Web1",
                "order_id": "order_Web1",
                "amount": 10000,
                "status": "captured"
              }
            }
          }
        }
        """;

        var bodyBytes = Encoding.UTF8.GetBytes(rawJson);
        var validSig = RazorpayWebhookHandler.ComputeSignatureHex(TestWebhookSecret, bodyBytes);

        var validResult = handler.VerifyAndParse(
            bodyBytes,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [RazorpayWebhookHandler.SignatureHeaderName] = validSig,
                [RazorpayWebhookHandler.EventIdHeaderName] = "evt_rzp_header_1"
            },
            DateTimeOffset.UtcNow);

        Assert.True(validResult.Succeeded);
        Assert.NotNull(validResult.Event);
        Assert.Equal("evt_rzp_header_1", validResult.Event!.ProviderEventId);
        Assert.Equal(NormalizedWebhookEventType.RefundSucceeded, validResult.Event.NormalizedType);
        Assert.Equal("rfnd_Web1", validResult.Event.ProviderReference);
        Assert.Equal("pay_Web1", validResult.Event.PaymentProviderReference);
        Assert.Equal("order_Web1", validResult.Event.ProviderOrderId);
        Assert.False(validResult.Event.IsSimulated);

        var badResult = handler.VerifyAndParse(
            bodyBytes,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [RazorpayWebhookHandler.SignatureHeaderName] = "00112233445566778899aabbccddeeff"
            },
            DateTimeOffset.UtcNow);

        Assert.False(badResult.Succeeded);
    }

    [Fact]
    public void RazorpayConfigValidator_ShouldEnforceSandboxPrefixAndSecrets()
    {
        var validErrors = RazorpayConfigValidator.Validate(CreateValidOptions(), isDevOrTesting: false);
        Assert.Empty(validErrors);

        var liveInSandbox = CreateValidOptions();
        liveInSandbox.KeyId = "rzp_live_123456";
        Assert.NotEmpty(RazorpayConfigValidator.Validate(liveInSandbox, isDevOrTesting: false));

        var liveMode = CreateValidOptions();
        liveMode.Mode = "Live";
        liveMode.KeyId = "rzp_live_123456";
        Assert.NotEmpty(RazorpayConfigValidator.Validate(liveMode, isDevOrTesting: false));

        Assert.Equal("Leaked key rzp_test_[REDACTED]", DiagnosticSanitizer.SanitizeText("Leaked key rzp_test_AbCdEf123456"));
    }

    private static RazorpayOptions CreateValidOptions() => new()
    {
        Enabled = true,
        Mode = "Sandbox",
        BaseUrl = "https://api.razorpay.com/v1/",
        KeyId = TestKeyId,
        KeySecret = TestKeySecret,
        WebhookSecret = TestWebhookSecret,
        TimeoutSeconds = 10,
        MaxSafeGetRetries = 2
    };

    private static RazorpayPaymentProvider CreateProvider(HttpMessageHandler handler)
    {
        return new RazorpayPaymentProvider(
            new SingleHandlerHttpClientFactory(handler),
            new StaticOptionsMonitor<RazorpayOptions>(CreateValidOptions()),
            NullLogger<RazorpayPaymentProvider>.Instance);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, object payload) =>
        new(code)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    private static string ComputeCheckoutSignature(string orderId, string paymentId, string secret)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{orderId}|{paymentId}"));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    private sealed class StubHttpHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

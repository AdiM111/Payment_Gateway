using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Providers;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

/// <summary>
/// Full API + SQL Server + Worker/Webhook integration tests covering Razorpay Sandbox adapter flows
/// using deterministic HTTP message mocks on RazorpayApiClient and preserving MockPaymentProvider.
/// </summary>
public sealed class RazorpayIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-rzp-key-987654321";
    private const string TestKeyId = "rzp_test_integKey123";
    private const string TestKeySecret = "rzp_test_integSecret_xyz_999";
    private const string TestWebhookSecret = "rzp_whsec_integ_secret_888";

    private readonly string _databaseName = $"PaymentGatewayDb_Razorpay_{Guid.NewGuid():N}";
    private readonly StubRazorpayHttpHandler _razorpayHttp = new();
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        var connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<PaymentGatewayDbContext>>();
                    services.AddDbContext<PaymentGatewayDbContext>(options =>
                        options.UseSqlServer(connectionString, sql =>
                            sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName)));

                    services.PostConfigure<AdminAuthOptions>(options =>
                    {
                        options.Enabled = true;
                        options.AllowStaticProvisioningKey = true;
                        options.ProvisioningKey = TestAdminKey;
                    });

                    services.PostConfigure<RazorpayOptions>(options =>
                    {
                        options.Enabled = true;
                        options.Mode = "Sandbox";
                        options.BaseUrl = "https://api.razorpay.com/v1/";
                        options.KeyId = TestKeyId;
                        options.KeySecret = TestKeySecret;
                        options.WebhookSecret = TestWebhookSecret;
                        options.TimeoutSeconds = 10;
                        options.MaxSafeGetRetries = 1;
                    });

                    services.AddHttpClient(RazorpayPaymentProvider.HttpClientName)
                        .ConfigurePrimaryHttpMessageHandler(() => _razorpayHttp);
                });
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task RazorpayEndToEnd_OrderVerifyCapturePartialAndFullRefundWithMockCompatibility_ShouldSucceed()
    {
        var (merchantAClient, _) = await ProvisionMerchantWithClientAsync("Razorpay Merchant A", ["INR", "USD"], "razorpay");
        var (merchantBClient, _) = await ProvisionMerchantWithClientAsync("Razorpay Merchant B", ["INR"], "razorpay");
        var (mockClient, _) = await ProvisionMerchantWithClientAsync("Mock Merchant", ["USD"], "mock");

        // 1. Order Creation + Idempotency + Secret Exclusion
        _razorpayHttp.EnqueueResponse(HttpMethod.Post, "/v1/orders", HttpStatusCode.OK, new
        {
            id = "order_RzpInt01",
            status = "created",
            amount = 50000,
            currency = "INR"
        });

        using var createReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-rzp-order-1",
            new CreatePaymentRequest(50000, "INR", MerchantReference: "RZP-ORD-101", Description: "Sandbox Order"));
        var createResp = await merchantAClient.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Accepted, createResp.StatusCode);

        var rawCreateJson = await createResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(TestKeySecret, rawCreateJson);
        Assert.DoesNotContain(TestWebhookSecret, rawCreateJson);

        var payment = JsonSerializer.Deserialize<PaymentDto>(rawCreateJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("RequiresAction", payment.Status);
        Assert.Equal("razorpay", payment.Provider);
        Assert.Equal("order_RzpInt01", payment.ProviderOrderId);
        Assert.NotNull(payment.Checkout);
        Assert.Equal(TestKeyId, payment.Checkout!.PublishableKeyId);
        Assert.Equal("sandbox", payment.Checkout.Mode);
        Assert.False(payment.IsSimulatedProvider);

        // Replay exact same Idempotency-Key + payload -> zero extra HTTP order calls
        using var replayReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-rzp-order-1",
            new CreatePaymentRequest(50000, "INR", MerchantReference: "RZP-ORD-101", Description: "Sandbox Order"));
        var replayResp = await merchantAClient.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        Assert.True(replayResp.Headers.Contains("X-Idempotent-Replay"));

        // Merchant isolation check
        var crossGet = await merchantBClient.GetAsync($"/api/v1/payments/{payment.PublicId}");
        Assert.Equal(HttpStatusCode.NotFound, crossGet.StatusCode);

        // 2. Tampered Signature -> rejected 422 without corrupting RequiresAction order
        using var badVerifyReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/verify",
            "idem-rzp-verify-bad",
            new VerifyPaymentRequest("order_RzpInt01", "pay_RzpInt01", "001122deadbeef"));
        var badVerifyResp = await merchantAClient.SendAsync(badVerifyReq);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badVerifyResp.StatusCode);

        var paymentAfterBad = await merchantAClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}");
        Assert.Equal("RequiresAction", paymentAfterBad!.Status);

        // 3. Valid Checkout Signature + Authoritative GET /v1/payments/{id} -> Authorized
        _razorpayHttp.EnqueueResponse(HttpMethod.Get, "/v1/payments/pay_RzpInt01", HttpStatusCode.OK, new
        {
            id = "pay_RzpInt01",
            order_id = "order_RzpInt01",
            amount = 50000,
            currency = "INR",
            status = "authorized",
            captured = false
        });

        var validSig = ComputeCheckoutSignature("order_RzpInt01", "pay_RzpInt01", TestKeySecret);
        using var verifyReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/verify",
            "idem-rzp-verify-ok",
            new VerifyPaymentRequest("order_RzpInt01", "pay_RzpInt01", validSig));
        var verifyResp = await merchantAClient.SendAsync(verifyReq);
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);
        var verifiedPayment = (await verifyResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", verifiedPayment.Status);
        Assert.Equal("pay_RzpInt01", verifiedPayment.ProviderReference);
        Assert.Equal("order_RzpInt01", verifiedPayment.ProviderOrderId);

        // 4. Capture via POST /v1/payments/{id}/capture -> Captured
        _razorpayHttp.EnqueueResponse(HttpMethod.Post, "/v1/payments/pay_RzpInt01/capture", HttpStatusCode.OK, new
        {
            id = "pay_RzpInt01",
            order_id = "order_RzpInt01",
            amount = 50000,
            currency = "INR",
            status = "captured",
            captured = true
        });

        using var capReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/capture",
            "idem-rzp-cap-1",
            new CapturePaymentRequest(50000));
        var capResp = await merchantAClient.SendAsync(capReq);
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
        var captured = (await capResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Captured", captured.Status);

        // 5. Partial Refund (Pending first) -> refund.processed webhook -> PartiallyRefunded -> Full Remaining Refund
        _razorpayHttp.EnqueueResponse(HttpMethod.Post, "/v1/payments/pay_RzpInt01/refund", HttpStatusCode.OK, new
        {
            id = "rfnd_RzpInt01",
            payment_id = "pay_RzpInt01",
            amount = 20000,
            status = "pending"
        });

        using var ref1Req = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-rzp-ref-1",
            new CreateRefundRequest(20000, "Partial refund"));
        var ref1Resp = await merchantAClient.SendAsync(ref1Req);
        Assert.Equal(HttpStatusCode.Accepted, ref1Resp.StatusCode);
        var ref1Dto = (await ref1Resp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Pending", ref1Dto.Status);
        Assert.Equal("rfnd_RzpInt01", ref1Dto.ProviderReference);

        // Duplicate refund request returns idempotent replay cleanly
        using var ref1Replay = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-rzp-ref-1",
            new CreateRefundRequest(20000, "Partial refund"));
        var ref1ReplayResp = await merchantAClient.SendAsync(ref1Replay);
        Assert.Equal(HttpStatusCode.Accepted, ref1ReplayResp.StatusCode);
        Assert.True(ref1ReplayResp.Headers.Contains("X-Idempotent-Replay"));

        // Deliver refund.processed webhook + test duplicate webhook idempotency
        var refundHookJson = JsonSerializer.Serialize(new
        {
            entity = "event",
            @event = "refund.processed",
            created_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            payload = new
            {
                refund = new { entity = new { id = "rfnd_RzpInt01", payment_id = "pay_RzpInt01", amount = 20000, status = "processed" } },
                payment = new { entity = new { id = "pay_RzpInt01", order_id = "order_RzpInt01", amount = 50000, status = "captured" } }
            }
        });

        using var anonClient = _factory.CreateClient();
        var ack1 = await SendSignedRazorpayWebhookAsync(anonClient, refundHookJson, "evt_rzp_ref_1");
        Assert.Equal(HttpStatusCode.OK, ack1.StatusCode);
        var ack1Body = (await ack1.Content.ReadFromJsonAsync<InboundWebhookAckDto>())!;
        Assert.Equal("Processed", ack1Body.Outcome);

        var ackDup = await SendSignedRazorpayWebhookAsync(anonClient, refundHookJson, "evt_rzp_ref_1");
        Assert.Equal(HttpStatusCode.OK, ackDup.StatusCode);
        var ackDupBody = (await ackDup.Content.ReadFromJsonAsync<InboundWebhookAckDto>())!;
        Assert.Equal("IgnoredDuplicate", ackDupBody.Outcome);

        var afterPartial = (await merchantAClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("PartiallyRefunded", afterPartial.Status);
        Assert.Equal(20000, afterPartial.RefundedAmount);

        // Remaining full refund -> immediate processed -> Payment becomes Refunded
        _razorpayHttp.EnqueueResponse(HttpMethod.Post, "/v1/payments/pay_RzpInt01/refund", HttpStatusCode.OK, new
        {
            id = "rfnd_RzpInt02",
            payment_id = "pay_RzpInt01",
            amount = 30000,
            status = "processed"
        });

        using var ref2Req = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-rzp-ref-2",
            new CreateRefundRequest(30000, "Remaining balance refund"));
        var ref2Resp = await merchantAClient.SendAsync(ref2Req);
        Assert.Equal(HttpStatusCode.Created, ref2Resp.StatusCode);

        var afterFull = (await merchantAClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Refunded", afterFull.Status);
        Assert.Equal(50000, afterFull.RefundedAmount);

        // 6. Verify existing MockPaymentProvider merchant continues operating normally
        using var mockPayReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-mock-compat-1",
            new CreatePaymentRequest(1200, "USD", MerchantReference: "MOCK-COMPAT-1"));
        var mockResp = await mockClient.SendAsync(mockPayReq);
        Assert.Equal(HttpStatusCode.Created, mockResp.StatusCode);
        var mockPayment = (await mockResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", mockPayment.Status);
        Assert.Equal("mock", mockPayment.Provider);
        Assert.True(mockPayment.IsSimulatedProvider);
    }

    [Fact]
    public async Task RazorpayWebhooks_OutOfOrderCaptureAndInvalidSignature_ShouldHandleSafely()
    {
        var (merchantClient, _) = await ProvisionMerchantWithClientAsync("Razorpay OutOfOrder Merchant", ["INR"], "razorpay");

        _razorpayHttp.EnqueueResponse(HttpMethod.Post, "/v1/orders", HttpStatusCode.OK, new
        {
            id = "order_OutOrder1",
            status = "created",
            amount = 15000,
            currency = "INR"
        });

        using var payReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-rzp-oo-1",
            new CreatePaymentRequest(15000, "INR", MerchantReference: "RZP-OO-1"));
        var payResp = await merchantClient.SendAsync(payReq);
        var payment = (await payResp.Content.ReadFromJsonAsync<PaymentDto>())!;

        using var anonClient = _factory.CreateClient();

        // Invalid signature must be rejected 401
        using var badHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/razorpay")
        {
            Content = new StringContent("{\"event\":\"payment.captured\"}", Encoding.UTF8, "application/json")
        };
        badHook.Headers.Add(RazorpayWebhookHandler.SignatureHeaderName, "deadbeef");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.SendAsync(badHook)).StatusCode);

        // Out-of-order payment.captured arrives BEFORE payment.authorized & BEFORE frontend /verify
        var capHookJson = JsonSerializer.Serialize(new
        {
            entity = "event",
            @event = "payment.captured",
            created_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            payload = new
            {
                payment = new { entity = new { id = "pay_OutOrder1", order_id = "order_OutOrder1", amount = 15000, status = "captured" } }
            }
        });
        var capAck = await SendSignedRazorpayWebhookAsync(anonClient, capHookJson, "evt_oo_cap_1");
        Assert.Equal(HttpStatusCode.OK, capAck.StatusCode);

        // Stale delayed payment.authorized arrives AFTER capture -> safely IgnoredDuplicate, status remains Captured
        var authHookJson = JsonSerializer.Serialize(new
        {
            entity = "event",
            @event = "payment.authorized",
            created_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            payload = new
            {
                payment = new { entity = new { id = "pay_OutOrder1", order_id = "order_OutOrder1", amount = 15000, status = "authorized" } }
            }
        });
        var staleAuthAck = await SendSignedRazorpayWebhookAsync(anonClient, authHookJson, "evt_oo_auth_2");
        Assert.Equal(HttpStatusCode.OK, staleAuthAck.StatusCode);
        var staleAuthBody = (await staleAuthAck.Content.ReadFromJsonAsync<InboundWebhookAckDto>())!;
        Assert.Equal("IgnoredDuplicate", staleAuthBody.Outcome);

        var finalPayment = (await merchantClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Captured", finalPayment.Status);
        Assert.Equal("pay_OutOrder1", finalPayment.ProviderReference);
    }

    private async Task<(HttpClient Client, string MerchantPublicId)> ProvisionMerchantWithClientAsync(
        string name,
        string[] currencies,
        string provider)
    {
        using var adminClient = _factory.CreateClient();
        adminClient.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);

        var mResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest(name, currencies, provider));
        mResp.EnsureSuccessStatusCode();
        var merchant = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var cResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchant.PublicId}/credentials",
            new CreateApiCredentialRequest($"{name} Key", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsRead,
                GatewayScopes.RefundsWrite,
                GatewayScopes.WebhooksRead,
                GatewayScopes.WebhooksWrite
            ], Environment: "Test"));
        cResp.EnsureSuccessStatusCode();
        var cred = (await cResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cred.PlaintextApiKey);
        return (client, merchant.PublicId);
    }

    private static HttpRequestMessage CreateIdempotentPost<T>(string uri, string key, T body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    private static async Task<HttpResponseMessage> SendSignedRazorpayWebhookAsync(
        HttpClient client,
        string rawJson,
        string eventId)
    {
        var bytes = Encoding.UTF8.GetBytes(rawJson);
        var sig = RazorpayWebhookHandler.ComputeSignatureHex(TestWebhookSecret, bytes);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/razorpay")
        {
            Content = new ByteArrayContent(bytes)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Add(RazorpayWebhookHandler.SignatureHeaderName, sig);
        req.Headers.Add(RazorpayWebhookHandler.EventIdHeaderName, eventId);
        return await client.SendAsync(req);
    }

    private static string ComputeCheckoutSignature(string orderId, string paymentId, string secret)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{orderId}|{paymentId}"));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    private sealed class StubRazorpayHttpHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(HttpMethod Method, string PathPrefix, HttpStatusCode Code, string Json)> _responses = new();

        public void EnqueueResponse(HttpMethod method, string pathSuffix, HttpStatusCode code, object payload)
        {
            _responses.Enqueue((method, pathSuffix, code, JsonSerializer.Serialize(payload)));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_responses.TryDequeue(out var entry))
            {
                return Task.FromResult(new HttpResponseMessage(entry.Code)
                {
                    Content = new StringContent(entry.Json, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{\"error\":{\"code\":\"NOT_CONFIGURED\",\"description\":\"Unexpected stub call.\"}}", Encoding.UTF8, "application/json")
            });
        }
    }
}

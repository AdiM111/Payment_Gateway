using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

public sealed class WebhooksIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase6-key-987654";
    private const string MockWebhookSecret = "mock_wh_secret_integration_test_123456";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase6ApiTest_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantAKey = string.Empty;
    private string _merchantBKey = string.Empty;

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
                        options.RequireMfaInProduction = true;
                        options.ProvisioningKey = TestAdminKey;
                    });

                    services.PostConfigure<MockWebhookOptions>(options =>
                    {
                        options.WebhookSecret = MockWebhookSecret;
                        options.WebhookTimestampToleranceSeconds = 300;
                    });
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync();
        }

        using var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);

        var mAResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest("Phase6 Merchant A", ["USD"], "mock"));
        var merchantA = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("Full", [
                GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsRead, GatewayScopes.RefundsWrite,
                GatewayScopes.WebhooksRead, GatewayScopes.WebhooksWrite
            ]));
        _merchantAKey = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest("Phase6 Merchant B", ["USD"], "mock"));
        var merchantB = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantB.PublicId}/credentials",
            new CreateApiCredentialRequest("Full B", [GatewayScopes.WebhooksRead, GatewayScopes.WebhooksWrite]));
        _merchantBKey = (await keyBResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task InboundWebhook_SignatureTimestampSizeLimitAndUnknownProvider_ShouldBeEnforced()
    {
        using var anon = _factory.CreateClient();
        var body = """{"eventId":"evt_bad_1","eventType":"payment.captured","providerReference":"mock_pay_none"}""";

        // Unknown provider -> 404
        using var unknownProvReq = CreateSignedMockWebhook(body, DateTimeOffset.UtcNow, MockWebhookSecret, "/api/v1/webhooks/unknownpsp");
        Assert.Equal(HttpStatusCode.NotFound, (await anon.SendAsync(unknownProvReq)).StatusCode);

        // Invalid signature -> 401
        using var badSigReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/mock")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        badSigReq.Headers.Add(MockProviderWebhookHandler.SignatureHeaderName, $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1=deadbeef");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(badSigReq)).StatusCode);

        // Expired timestamp -> 401
        using var expiredReq = CreateSignedMockWebhook(body, DateTimeOffset.UtcNow.AddMinutes(-15), MockWebhookSecret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(expiredReq)).StatusCode);

        // Oversized payload (> 256 KiB) -> 413
        var hugePayload = new string('a', 270_000);
        using var oversizedReq = CreateSignedMockWebhook(hugePayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        var oversizedResp = await anon.SendAsync(oversizedReq);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversizedResp.StatusCode);
    }

    [Fact]
    public async Task InboundWebhook_PaymentAndRefundReconciliationDuplicatesAndOutOfOrderEvents_ShouldWorkAtomically()
    {
        using var merchantClient = CreateMerchantClient(_merchantAKey);
        using var anon = _factory.CreateClient();

        // 1. Create an Authorized payment
        using var createPayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(4000, "USD", MerchantReference: "WH-PAY-1"))
        };
        createPayReq.Headers.Add("Idempotency-Key", "idem-wh-pay-1");
        var payment = (await (await merchantClient.SendAsync(createPayReq)).Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", payment.Status);

        // 2. Send valid payment.captured webhook -> Payment transitions to Captured
        var capPayload = JsonSerializer.Serialize(new
        {
            eventId = "evt_cap_001",
            eventType = "payment.captured",
            providerReference = payment.ProviderReference,
            capturedMinorUnits = 4000
        });
        using var capReq = CreateSignedMockWebhook(capPayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        var capResp = await anon.SendAsync(capReq);
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
        var ack1 = (await capResp.Content.ReadFromJsonAsync<InboundWebhookAckDto>())!;
        Assert.Equal("Processed", ack1.Outcome);

        var updatedPayment = (await merchantClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Captured", updatedPayment.Status);
        Assert.Equal(4000, updatedPayment.CapturedAmount);

        // 3. Concurrent duplicate webhook with same eventId -> safely deduplicated
        using var dup1 = CreateSignedMockWebhook(capPayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        using var dup2 = CreateSignedMockWebhook(capPayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        var dupResponses = await Task.WhenAll(anon.SendAsync(dup1), anon.SendAsync(dup2));
        Assert.All(dupResponses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        // 4. Out-of-order late payment.authorized webhook on Captured payment -> safely ignored, stays Captured!
        var lateAuthPayload = JsonSerializer.Serialize(new
        {
            eventId = "evt_late_auth_001",
            eventType = "payment.authorized",
            providerReference = payment.ProviderReference
        });
        using var lateAuthReq = CreateSignedMockWebhook(lateAuthPayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        var lateAuthResp = await anon.SendAsync(lateAuthReq);
        Assert.Equal(HttpStatusCode.OK, lateAuthResp.StatusCode);
        Assert.Equal("IgnoredDuplicate", (await lateAuthResp.Content.ReadFromJsonAsync<InboundWebhookAckDto>())!.Outcome);

        var stillCaptured = (await merchantClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Captured", stillCaptured.Status);

        // 5. Create Pending refund -> reconcile via refund.succeeded webhook -> Payment becomes Refunded!
        using var createRefReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{payment.PublicId}/refunds")
        {
            Content = JsonContent.Create(new CreateRefundRequest(4000, "mock_refund_pending webhook test"))
        };
        createRefReq.Headers.Add("Idempotency-Key", "idem-wh-ref-1");
        var pendingRefund = (await (await merchantClient.SendAsync(createRefReq)).Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Pending", pendingRefund.Status);

        var refSuccPayload = JsonSerializer.Serialize(new
        {
            eventId = "evt_ref_succ_001",
            eventType = "refund.succeeded",
            providerReference = pendingRefund.ProviderReference
        });
        using var refSuccReq = CreateSignedMockWebhook(refSuccPayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        var refSuccResp = await anon.SendAsync(refSuccReq);
        Assert.Equal(HttpStatusCode.OK, refSuccResp.StatusCode);

        var finalRefund = (await merchantClient.GetFromJsonAsync<RefundDto>($"/api/v1/refunds/{pendingRefund.PublicId}"))!;
        Assert.Equal("Succeeded", finalRefund.Status);
        var finalPayment = (await merchantClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Refunded", finalPayment.Status);

        // 6. Invalid state transition via webhook (payment.captured on Cancelled payment) -> ProviderEvent Failed
        using var createCancelPayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(1000, "USD", MerchantReference: "WH-PAY-CANCEL"))
        };
        createCancelPayReq.Headers.Add("Idempotency-Key", "idem-wh-cancel-p");
        var pToCancel = (await (await merchantClient.SendAsync(createCancelPayReq)).Content.ReadFromJsonAsync<PaymentDto>())!;
        await merchantClient.PostAsJsonAsync($"/api/v1/payments/{pToCancel.PublicId}/cancel", new CancelPaymentRequest("Done"));

        var badCapPayload = JsonSerializer.Serialize(new
        {
            eventId = "evt_invalid_trans_001",
            eventType = "payment.captured",
            providerReference = pToCancel.ProviderReference,
            capturedMinorUnits = 1000
        });
        using var badCapReq = CreateSignedMockWebhook(badCapPayload, DateTimeOffset.UtcNow, MockWebhookSecret);
        var badCapResp = await anon.SendAsync(badCapReq);
        Assert.Equal(HttpStatusCode.OK, badCapResp.StatusCode);
        Assert.Equal("Failed", (await badCapResp.Content.ReadFromJsonAsync<InboundWebhookAckDto>())!.Outcome);
    }

    [Fact]
    public async Task MerchantWebhookEndpoints_CrudSecretRotationSsrfAndIsolation_ShouldBeEnforced()
    {
        using var clientA = CreateMerchantClient(_merchantAKey);
        using var clientB = CreateMerchantClient(_merchantBKey);

        // SSRF blocked URL -> 422
        var ssrfResp = await clientA.PostAsJsonAsync(
            "/api/v1/webhooks/endpoints",
            new CreateWebhookEndpointRequest("https://127.0.0.1/hook", ["payment.captured"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ssrfResp.StatusCode);

        // Valid HTTPS endpoint -> 201 with one-time signing secret
        var createResp = await clientA.PostAsJsonAsync(
            "/api/v1/webhooks/endpoints",
            new CreateWebhookEndpointRequest("https://webhooks.merchant-a.example.com/events", ["payment.captured", "refund.succeeded"]));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<CreatedMerchantWebhookEndpointDto>())!;
        Assert.StartsWith("whsec_", created.SigningSecret, StringComparison.Ordinal);

        // List endpoints never exposes secrets
        var listJson = await clientA.GetStringAsync("/api/v1/webhooks/endpoints");
        Assert.DoesNotContain(created.SigningSecret, listJson, StringComparison.Ordinal);

        // Rotate secret -> returns new secret once
        var rotateResp = await clientA.PostAsync($"/api/v1/webhooks/endpoints/{created.Endpoint.PublicId}/rotate-secret", null);
        Assert.Equal(HttpStatusCode.OK, rotateResp.StatusCode);
        var rotated = (await rotateResp.Content.ReadFromJsonAsync<RotatedWebhookSecretDto>())!;
        Assert.StartsWith("whsec_", rotated.NewSigningSecret, StringComparison.Ordinal);
        Assert.NotEqual(created.SigningSecret, rotated.NewSigningSecret);

        // Deactivate & Activate
        Assert.Equal(
            HttpStatusCode.OK,
            (await clientA.PostAsync($"/api/v1/webhooks/endpoints/{created.Endpoint.PublicId}/deactivate", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await clientA.PostAsync($"/api/v1/webhooks/endpoints/{created.Endpoint.PublicId}/activate", null)).StatusCode);

        // Cross-merchant endpoint access -> 404
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await clientB.PostAsync($"/api/v1/webhooks/endpoints/{created.Endpoint.PublicId}/rotate-secret", null)).StatusCode);
    }

    private HttpClient CreateMerchantClient(string apiKey)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }

    private static HttpRequestMessage CreateSignedMockWebhook(
        string jsonBody,
        DateTimeOffset timestamp,
        string secret,
        string path = "/api/v1/webhooks/mock")
    {
        var bytes = Encoding.UTF8.GetBytes(jsonBody);
        var ts = timestamp.ToUnixTimeSeconds();
        var sig = MockProviderWebhookHandler.ComputeSignatureHex(secret, ts, bytes);

        var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(bytes)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Add(MockProviderWebhookHandler.SignatureHeaderName, $"t={ts},v1={sig}");
        return req;
    }
}

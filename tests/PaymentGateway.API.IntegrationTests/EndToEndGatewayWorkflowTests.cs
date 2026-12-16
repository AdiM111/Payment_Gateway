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
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

/// <summary>
/// Full 17-step end-to-end verification using real SQL Server persistence, JWT/cookie auth,
/// deterministic MockPaymentProvider, OutboxProcessor, WebhookDeliveryProcessor, and ReconciliationProcessor.
/// </summary>
public sealed class EndToEndGatewayWorkflowTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-e2e-key-987654321";
    private const string TestJwtSigningKey = "e2e-test-jwt-signing-key-with-plenty-of-entropy-0123456789abcdef";
    private const string MockWebhookSecret = "e2e_mock_webhook_secret_key_12345";
    private readonly string _databaseName = $"PaymentGatewayDb_E2E_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private readonly SequenceStubWebhookSender _stubSender = new();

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

                    services.RemoveAll<IWebhookHttpSender>();
                    services.AddSingleton<IWebhookHttpSender>(_stubSender);

                    services.PostConfigure<AdminAuthOptions>(options =>
                    {
                        options.Enabled = true;
                        options.AllowStaticProvisioningKey = true;
                        options.RequireMfaInProduction = true;
                        options.ProvisioningKey = TestAdminKey;
                    });

                    services.PostConfigure<JwtOptions>(options =>
                    {
                        options.Issuer = "PaymentGateway.API";
                        options.Audience = "PaymentGateway.AdminConsole";
                        options.SigningKey = TestJwtSigningKey;
                        options.AccessTokenLifetimeMinutes = 15;
                        options.RefreshTokenLifetimeDays = 7;
                    });

                    services.PostConfigure<PasswordHashingOptions>(options => options.Iterations = 100_000);
                    services.PostConfigure<MockWebhookOptions>(options =>
                    {
                        options.WebhookSecret = MockWebhookSecret;
                        options.WebhookTimestampToleranceSeconds = 300;
                    });
                    services.PostConfigure<ReconciliationOptions>(options =>
                    {
                        options.StaleThresholdSeconds = 0;
                    });
                    services.PostConfigure<DevelopmentAdminSeedOptions>(options => options.Enabled = false);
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
    public async Task FullGatewayWorkflow_All17OperationalSteps_ShouldExecuteEndToEnd()
    {
        // 1. Admin provisioning (bootstrap SuperAdmin)
        using (var provClient = _factory.CreateClient())
        {
            provClient.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
            var bootstrap = await provClient.PostAsJsonAsync(
                "/api/v1/admin/users/bootstrap",
                new CreateAdminUserRequest("E2E Root Admin", "root@e2e.test", "E2ESuper!Pass123", "SuperAdmin", false));
            Assert.Equal(HttpStatusCode.Created, bootstrap.StatusCode);
        }

        // 2. Admin login + 3. Refresh-token rotation
        using var adminClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        });
        var loginResp = await adminClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("root@e2e.test", "E2ESuper!Pass123"));
        loginResp.EnsureSuccessStatusCode();
        var session1 = (await loginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;

        using var refreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new { })
        };
        refreshReq.Headers.Add("X-CSRF-Token", session1.CsrfToken);
        var refreshResp = await adminClient.SendAsync(refreshReq);
        refreshResp.EnsureSuccessStatusCode();
        var session2 = (await refreshResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session2.AccessToken);

        // 4. Merchant creation
        var merchantResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("E2E Merchant Store", ["USD"], "mock"));
        Assert.Equal(HttpStatusCode.Created, merchantResp.StatusCode);
        var merchant = (await merchantResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        // 5. Merchant API credential generation
        var credResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchant.PublicId}/credentials",
            new CreateApiCredentialRequest("E2E Live-Sim Key", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsRead,
                GatewayScopes.RefundsWrite,
                GatewayScopes.WebhooksRead,
                GatewayScopes.WebhooksWrite
            ], Environment: "Test"));
        Assert.Equal(HttpStatusCode.Created, credResp.StatusCode);
        var createdCred = (await credResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;

        // 6. Merchant API authentication
        using var merchantClient = _factory.CreateClient();
        merchantClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", createdCred.PlaintextApiKey);
        var meResp = await merchantClient.GetAsync("/api/v1/merchant/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

        // Register a merchant webhook endpoint before creating payments
        var epResp = await merchantClient.PostAsJsonAsync(
            "/api/v1/webhooks/endpoints",
            new CreateWebhookEndpointRequest("https://merchant-e2e.example/hooks", ["*"]));
        Assert.Equal(HttpStatusCode.Created, epResp.StatusCode);

        // 7. Payment creation (Authorized + Idempotency + a Timeout payment for step 16 Reconciliation)
        using var payReq1 = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-e2e-pay-1",
            new CreatePaymentRequest(5000, "USD", MerchantReference: "E2E-ORDER-1"));
        var payResp1 = await merchantClient.SendAsync(payReq1);
        Assert.Equal(HttpStatusCode.Created, payResp1.StatusCode);
        var payment1 = (await payResp1.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", payment1.Status);

        using var payReqTimeout = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-e2e-pay-timeout",
            new CreatePaymentRequest(3000, "USD", MerchantReference: "ORD-mock_timeout-e2e"));
        var payRespTimeout = await merchantClient.SendAsync(payReqTimeout);
        Assert.Equal(HttpStatusCode.Accepted, payRespTimeout.StatusCode);
        var timeoutPayment = (await payRespTimeout.Content.ReadFromJsonAsync<PaymentDto>())!;

        // 8. Payment status update (Capture)
        using var capReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment1.PublicId}/capture",
            "idem-e2e-cap-1",
            new CapturePaymentRequest(5000));
        var capResp = await merchantClient.SendAsync(capReq);
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
        var captured = (await capResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Captured", captured.Status);

        // 9. Provider webhook handling (inbound signed event for separate Authorized payment)
        using var payReq2 = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-e2e-pay-2",
            new CreatePaymentRequest(2000, "USD", MerchantReference: "E2E-ORDER-2"));
        var payment2 = (await (await merchantClient.SendAsync(payReq2)).Content.ReadFromJsonAsync<PaymentDto>())!;
        var hookBody = JsonSerializer.Serialize(new
        {
            eventId = "evt_e2e_cap_2",
            eventType = "payment.captured",
            providerReference = payment2.ProviderReference,
            capturedMinorUnits = 2000
        });
        using var hookReq = CreateSignedMockWebhook(hookBody, DateTimeOffset.UtcNow);
        using var anonClient = _factory.CreateClient();
        var hookResp = await anonClient.SendAsync(hookReq);
        Assert.Equal(HttpStatusCode.OK, hookResp.StatusCode);
        var payment2After = (await merchantClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment2.PublicId}"))!;
        Assert.Equal("Captured", payment2After.Status);

        // 10. Refund creation (partial refund -> PartiallyRefunded)
        using var refReq = CreateIdempotentPost(
            $"/api/v1/payments/{captured.PublicId}/refunds",
            "idem-e2e-ref-1",
            new CreateRefundRequest(1500, "Customer partial adjustment"));
        var refResp = await merchantClient.SendAsync(refReq);
        Assert.Equal(HttpStatusCode.Created, refResp.StatusCode);
        var refund = (await refResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Succeeded", refund.Status);

        // 11. Outbox processing & 12. Merchant webhook delivery (transient 503 then retry -> 200 Succeeded)
        _stubSender.QueueResult(new WebhookSendResult(false, true, 503, "Upstream unavailable"));
        _stubSender.QueueResult(new WebhookSendResult(true, false, 200, "OK"));

        using (var scope = _factory.Services.CreateScope())
        {
            var outboxProcessor = scope.ServiceProvider.GetRequiredService<IOutboxProcessor>();
            var outboxProcessed = await outboxProcessor.ProcessBatchAsync(50);
            Assert.True(outboxProcessed > 0);

            var deliveryProcessor = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryProcessor>();
            await deliveryProcessor.ProcessBatchAsync(50);
            // Make sure queued next-attempt timestamp becomes eligible or manually retry in step 13
        }

        // 13. Manual Webhook retry on an eligible failed delivery
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var retryingDelivery = await db.WebhookDeliveries
                .OrderByDescending(d => d.CreatedAtUtc)
                .FirstAsync(d => d.LastResponseStatusCode == 503);

            // Force PermanentFailure cleanly so Admin manual retry can demonstrate eligibility recovery
            retryingDelivery.MarkPermanentFailure(503, "Simulated exhaustion for Admin retry", DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();

            var retryResp = await adminClient.PostAsync($"/api/v1/admin/webhooks/deliveries/{retryingDelivery.Id}/retry", null);
            Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);

            var retryResult = (await retryResp.Content.ReadFromJsonAsync<RetryWebhookDeliveryResultDto>())!;
            Assert.Equal("Succeeded", retryResult.Status);
            Assert.Equal(200, retryResult.LastResponseStatusCode);

            var refreshed = await db.WebhookDeliveries
                .AsNoTracking()
                .FirstAsync(d => d.Id == retryingDelivery.Id);
            Assert.Equal(WebhookDeliveryStatus.Succeeded, refreshed.Status);
        }

        // 14. Audit log verification + 15. Outbox monitoring verification
        var auditLogs = await adminClient.GetFromJsonAsync<PagedResult<AdminAuditLogSummaryDto>>("/api/v1/admin/audit-logs?pageSize=20");
        Assert.NotNull(auditLogs);
        Assert.NotEmpty(auditLogs!.Items);

        var outboxPage = await adminClient.GetFromJsonAsync<PagedResult<AdminOutboxSummaryDto>>("/api/v1/admin/outbox?pageSize=20");
        Assert.NotNull(outboxPage);
        Assert.NotEmpty(outboxPage!.Items);

        // 16. Reconciliation detects Mismatch then ReconciliationProcessor resolves it
        var recBefore = await adminClient.GetFromJsonAsync<PagedResult<AdminReconciliationSummaryDto>>("/api/v1/admin/reconciliation?result=Mismatch");
        Assert.NotNull(recBefore);
        Assert.Contains(recBefore!.Items, r => r.ReconciliationId == timeoutPayment.PublicId);

        using (var scope = _factory.Services.CreateScope())
        {
            var recProcessor = scope.ServiceProvider.GetRequiredService<IReconciliationProcessor>();
            var recCount = await recProcessor.ReconcilePendingAsync(20);
            Assert.True(recCount >= 1);
        }

        var recAfter = await adminClient.GetFromJsonAsync<PagedResult<AdminReconciliationSummaryDto>>("/api/v1/admin/reconciliation?result=Reconciled");
        Assert.NotNull(recAfter);
        Assert.Contains(recAfter!.Items, r => r.ReconciliationId == timeoutPayment.PublicId);

        // 17a. API credential revocation -> immediate 401
        var revokeResp = await adminClient.PostAsync(
            $"/api/v1/admin/api-credentials/{createdCred.Credential.PublicId}/revoke",
            null);
        Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await merchantClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        // 17b. Admin logout -> session revoked & refresh rejected 401
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { })
        };
        logoutReq.Headers.Add("X-CSRF-Token", session2.CsrfToken);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.SendAsync(logoutReq)).StatusCode);

        using var afterLogoutRefresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new { })
        };
        afterLogoutRefresh.Headers.Add("X-CSRF-Token", session2.CsrfToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await adminClient.SendAsync(afterLogoutRefresh)).StatusCode);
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

    private static HttpRequestMessage CreateSignedMockWebhook(string rawJson, DateTimeOffset timestampUtc)
    {
        var ts = timestampUtc.ToUnixTimeSeconds();
        var bodyBytes = Encoding.UTF8.GetBytes(rawJson);
        var hex = MockProviderWebhookHandler.ComputeSignatureHex(MockWebhookSecret, ts, bodyBytes);

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/mock")
        {
            Content = new ByteArrayContent(bodyBytes)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Add(MockProviderWebhookHandler.SignatureHeaderName, $"t={ts},v1={hex}");
        return req;
    }

    private sealed class SequenceStubWebhookSender : IWebhookHttpSender
    {
        private readonly Queue<WebhookSendResult> _queue = new();

        public void QueueResult(WebhookSendResult result) => _queue.Enqueue(result);

        public Task<WebhookSendResult> SendAsync(
            string destinationUrl,
            byte[] bodyBytes,
            WebhookSignatureHeaders signatureHeaders,
            CancellationToken cancellationToken = default)
        {
            lock (_queue)
            {
                return Task.FromResult(_queue.Count > 0 ? _queue.Dequeue() : new WebhookSendResult(true, false, 200, "OK"));
            }
        }
    }
}

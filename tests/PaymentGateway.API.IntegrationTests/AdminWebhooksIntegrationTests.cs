using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

public sealed class AdminWebhooksIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase77-key-123456";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase77Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private readonly StubWebhookHttpSender _stubSender = new();

    private string _merchantAPublicId = string.Empty;
    private string _merchantBPublicId = string.Empty;
    private string _merchantAKey = string.Empty;
    private string _merchantBKey = string.Empty;
    private string _endpointAId = string.Empty;
    private string _endpointBId = string.Empty;
    private Guid _failedDeliveryAId;
    private Guid _pendingDeliveryBId;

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
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync();
        }

        using var admin = CreateAdminClient();

        var mAResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase77 Alpha Merchant",
            ["USD"],
            "mock"));
        var merchantA = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantAPublicId = merchantA.PublicId;

        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("A Webhook Key", [
                GatewayScopes.WebhooksRead,
                GatewayScopes.WebhooksWrite
            ]));
        _merchantAKey = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase77 Beta Merchant",
            ["USD"],
            "mock"));
        var merchantB = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantBPublicId = merchantB.PublicId;

        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantB.PublicId}/credentials",
            new CreateApiCredentialRequest("B Webhook Key", [
                GatewayScopes.WebhooksRead,
                GatewayScopes.WebhooksWrite
            ]));
        _merchantBKey = (await keyBResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        using var clientA = CreateMerchantClient(_merchantAKey);
        var epAResp = await clientA.PostAsJsonAsync("/api/v1/webhooks/endpoints", new CreateWebhookEndpointRequest(
            "https://webhooks.alpha.example.com/hook",
            ["payment.captured"]));
        epAResp.EnsureSuccessStatusCode();
        _endpointAId = (await epAResp.Content.ReadFromJsonAsync<CreatedMerchantWebhookEndpointDto>())!.Endpoint.PublicId;

        using var clientB = CreateMerchantClient(_merchantBKey);
        var epBResp = await clientB.PostAsJsonAsync("/api/v1/webhooks/endpoints", new CreateWebhookEndpointRequest(
            "https://webhooks.beta.example.com/hook",
            ["refund.succeeded"]));
        epBResp.EnsureSuccessStatusCode();
        _endpointBId = (await epBResp.Content.ReadFromJsonAsync<CreatedMerchantWebhookEndpointDto>())!.Endpoint.PublicId;

        // Seed realistic Failed (with token leak pattern in LastError) & Pending WebhookDeliveries
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var now = DateTimeOffset.UtcNow;
            var epA = await db.MerchantWebhookEndpoints.FirstAsync(e => e.PublicId == _endpointAId);
            var epB = await db.MerchantWebhookEndpoints.FirstAsync(e => e.PublicId == _endpointBId);

            var outboxA = OutboxMessage.Create("Payment", Guid.NewGuid(), "payment.captured", "{\"ok\":true}", now.AddMinutes(-5));
            var outboxB = OutboxMessage.Create("Refund", Guid.NewGuid(), "refund.succeeded", "{\"ok\":true}", now.AddMinutes(-1));
            db.OutboxMessages.AddRange(outboxA, outboxB);

            var failedDelivery = WebhookDelivery.Create(outboxA.Id, epA.Id, "payment.captured", now.AddMinutes(-5), maxAttempts: 3);
            failedDelivery.MarkPermanentFailure(500, "Upstream rejected Bearer whsec_sensitive_secret_abc", now.AddMinutes(-4));
            _failedDeliveryAId = failedDelivery.Id;

            var pendingDelivery = WebhookDelivery.Create(outboxB.Id, epB.Id, "refund.succeeded", now.AddMinutes(-1), maxAttempts: 3);
            _pendingDeliveryBId = pendingDelivery.Id;

            db.WebhookDeliveries.AddRange(failedDelivery, pendingDelivery);
            await db.SaveChangesAsync();
        }
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AdminWebhooks_ShouldEnforceSecuritySsrfPaginationDetailsAndSafeRetries()
    {
        // Unauthenticated -> 401
        using var anon = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/webhooks/endpoints")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/webhooks/deliveries")).StatusCode);

        // Merchant Bearer key -> rejected on Admin endpoints
        using var clientA = CreateMerchantClient(_merchantAKey);
        using var clientB = CreateMerchantClient(_merchantBKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await clientA.GetAsync("/api/v1/admin/webhooks/endpoints")).StatusCode);

        // Merchant isolation: Merchant B cannot update Merchant A endpoint or retry Merchant A delivery
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await clientB.PutAsJsonAsync($"/api/v1/webhooks/endpoints/{_endpointAId}", new UpdateWebhookEndpointRequest(
                "https://attacker.example.com/hook",
                ["payment.captured"]))).StatusCode);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await clientB.PostAsync($"/api/v1/webhooks/deliveries/{_failedDeliveryAId}/retry", null)).StatusCode);

        using var admin = CreateAdminClient();

        // Admin endpoint listing + pagination (pageSize=1 -> NextCursor -> page 2)
        var epPage1 = await admin.GetFromJsonAsync<PagedResult<AdminWebhookEndpointSummaryDto>>(
            "/api/v1/admin/webhooks/endpoints?pageSize=1");
        Assert.NotNull(epPage1);
        Assert.Single(epPage1!.Items);
        Assert.True(epPage1.HasMore);

        var epPage2 = await admin.GetFromJsonAsync<PagedResult<AdminWebhookEndpointSummaryDto>>(
            $"/api/v1/admin/webhooks/endpoints?pageSize=1&cursor={Uri.EscapeDataString(epPage1.NextCursor!)}");
        Assert.NotNull(epPage2);
        Assert.Single(epPage2!.Items);

        // Admin endpoint details never expose secrets
        var epDetailRaw = await admin.GetStringAsync($"/api/v1/admin/webhooks/endpoints/{_endpointAId}");
        Assert.DoesNotContain("SecretReference", epDetailRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SigningSecret", epDetailRaw, StringComparison.OrdinalIgnoreCase);

        // SSRF validation rejects loopback/private IP updates (both Admin & Merchant)
        var ssrfResp = await admin.PutAsJsonAsync(
            $"/api/v1/admin/webhooks/endpoints/{_endpointAId}",
            new UpdateWebhookEndpointRequest("https://127.0.0.1/internal", ["payment.captured"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ssrfResp.StatusCode);

        // Valid Admin endpoint update persists URL and subscribed events
        var validUpdate = await admin.PutAsJsonAsync(
            $"/api/v1/admin/webhooks/endpoints/{_endpointAId}",
            new UpdateWebhookEndpointRequest("https://hooks.alpha-new.example.com/events", ["payment.captured", "refund.succeeded"]));
        Assert.Equal(HttpStatusCode.OK, validUpdate.StatusCode);
        var updatedEp = (await validUpdate.Content.ReadFromJsonAsync<MerchantWebhookEndpointDto>())!;
        Assert.Equal("https://hooks.alpha-new.example.com/events", updatedEp.Url);

        // Delivery listing + filter by status + sanitized error redaction
        var delivList = await admin.GetFromJsonAsync<PagedResult<AdminWebhookDeliverySummaryDto>>(
            $"/api/v1/admin/webhooks/deliveries?merchantId={_merchantAPublicId}&status=Failed");
        Assert.NotNull(delivList);
        Assert.Single(delivList!.Items);
        var failedItem = delivList.Items.First();
        Assert.DoesNotContain("whsec_sensitive_secret_abc", failedItem.SanitizedError ?? string.Empty);
        Assert.True(failedItem.CanRetry);

        // Admin cannot retry Pending/queued delivery -> 409 Conflict
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await admin.PostAsync($"/api/v1/admin/webhooks/deliveries/{_pendingDeliveryBId}/retry", null)).StatusCode);

        // Deactivate endpoint -> retry blocked (422), then Reactivate
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/admin/webhooks/endpoints/{_endpointAId}/deactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsync($"/api/v1/admin/webhooks/deliveries/{_failedDeliveryAId}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/admin/webhooks/endpoints/{_endpointAId}/activate", null)).StatusCode);

        // Retry eligible Failed delivery on Active endpoint -> dispatches via StubWebhookHttpSender -> Succeeded!
        _stubSender.NextResult = new WebhookSendResult(true, false, 200, null);
        var retryResp = await admin.PostAsync($"/api/v1/admin/webhooks/deliveries/{_failedDeliveryAId}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);
        var retryDto = (await retryResp.Content.ReadFromJsonAsync<RetryWebhookDeliveryResultDto>())!;
        Assert.Equal("Succeeded", retryDto.Status);
        Assert.Equal(200, retryDto.LastResponseStatusCode);

        // Retrying an already Succeeded delivery -> 422 UnprocessableEntity
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsync($"/api/v1/admin/webhooks/deliveries/{_failedDeliveryAId}/retry", null)).StatusCode);

        // Delivery details include AuditEntry history
        var detailDto = await admin.GetFromJsonAsync<AdminWebhookDeliveryDetailsDto>(
            $"/api/v1/admin/webhooks/deliveries/{_failedDeliveryAId}");
        Assert.NotNull(detailDto);
        Assert.False(detailDto!.CanRetry);
        Assert.Contains(detailDto.AuditHistory, a => a.EventType == "webhook_delivery.retry_requested");
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private HttpClient CreateMerchantClient(string apiKey)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }

    private sealed class StubWebhookHttpSender : IWebhookHttpSender
    {
        public WebhookSendResult NextResult { get; set; } = new(true, false, 200, null);

        public Task<WebhookSendResult> SendAsync(
            string destinationUrl,
            byte[] bodyBytes,
            WebhookSignatureHeaders signatureHeaders,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(NextResult);
        }
    }
}

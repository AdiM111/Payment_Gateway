using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

public sealed class ConcurrencyAndLoadConsistencyTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase723-key-123456";
    private const string TestMockWebhookSecret = "whsec_phase723_concurrency_secret_123";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _databaseName = $"PaymentGatewayDb_Phase723Conc_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantPublicId = string.Empty;
    private string _merchantKey = string.Empty;
    private string _credentialPublicId = string.Empty;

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
                        options.RequireMfaInProduction = false;
                        options.ProvisioningKey = TestAdminKey;
                    });

                    services.PostConfigure<MockWebhookOptions>(options =>
                    {
                        options.WebhookSecret = TestMockWebhookSecret;
                    });

                    services.PostConfigure<PaymentRateLimitingOptions>(options => options.PermitLimit = 1000);
                    services.PostConfigure<RefundRateLimitingOptions>(options => options.PermitLimit = 1000);
                    services.PostConfigure<WebhookInboundRateLimitingOptions>(options => options.PermitLimit = 1000);
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync();
        }

        using var admin = CreateAdminClient();
        var mResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase723 Concurrency Corp",
            ["USD"],
            "mock"));
        mResp.EnsureSuccessStatusCode();
        _merchantPublicId = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!.PublicId;

        var keyResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantPublicId}/credentials",
            new CreateApiCredentialRequest(
                "Concurrency Key",
                GatewayScopes.All.ToArray(),
                Environment: "Test"));
        keyResp.EnsureSuccessStatusCode();
        var createdKey = (await keyResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;
        _merchantKey = createdKey.PlaintextApiKey;
        _credentialPublicId = createdKey.Credential.PublicId;
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        SqlConnection.ClearAllPools();

        try
        {
            await using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
            await conn.OpenAsync();
            var escaped = _databaseName.Replace("]", "]]", StringComparison.Ordinal);
            var literal = _databaseName.Replace("'", "''", StringComparison.Ordinal);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"IF DB_ID(N'{literal}') IS NOT NULL BEGIN ALTER DATABASE [{escaped}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{escaped}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            // Ignore cleanup lock races
        }
    }

    [Fact]
    public async Task PaymentCreate_SameIdempotencyKeyUnderConcurrency_ShouldProduceSinglePaymentRecord()
    {
        const string sharedKey = "conc-idem-pay-20";
        const string sharedRef = "ORD-CONC-IDEM-01";

        var tasks = Enumerable.Range(0, 20).Select(async _ =>
        {
            using var client = CreateMerchantClient(_merchantKey);
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
            {
                Content = JsonContent.Create(new CreatePaymentRequest(
                    3500,
                    "USD",
                    MerchantReference: sharedRef,
                    CaptureImmediately: true))
            };
            req.Headers.Add("Idempotency-Key", sharedKey);
            using var resp = await client.SendAsync(req);
            return resp.StatusCode;
        }).ToArray();

        var codes = await Task.WhenAll(tasks);
        Assert.DoesNotContain(codes, c => (int)c >= 500);
        Assert.Contains(codes, c => c is HttpStatusCode.Created or HttpStatusCode.OK);
        Assert.All(codes, c => Assert.True(
            c is HttpStatusCode.Created or HttpStatusCode.OK or HttpStatusCode.Conflict,
            $"Unexpected status code under idempotent concurrency: {c}"));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var paymentCount = await db.Payments.AsNoTracking().CountAsync(p => p.MerchantReference == sharedRef);
        Assert.Equal(1, paymentCount);
    }

    [Fact]
    public async Task RefundCreate_ConcurrentPartialRefunds_ShouldPreventOverRefunding()
    {
        using var setupClient = CreateMerchantClient(_merchantKey);
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(
                5000,
                "USD",
                MerchantReference: "ORD-CONC-REFUND-01",
                CaptureImmediately: true))
        };
        createReq.Headers.Add("Idempotency-Key", "conc-ref-pay-setup");
        var payResp = await setupClient.SendAsync(createReq);
        payResp.EnsureSuccessStatusCode();
        var payment = (await payResp.Content.ReadFromJsonAsync<PaymentDto>())!;

        var tasks = Enumerable.Range(0, 15).Select(async i =>
        {
            using var client = CreateMerchantClient(_merchantKey);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{payment.PublicId}/refunds")
            {
                Content = JsonContent.Create(new CreateRefundRequest(
                    Amount: 1000,
                    Reason: $"Conc partial {i}",
                    MerchantReference: $"REF-CONC-{i}"))
            };
            req.Headers.Add("Idempotency-Key", $"conc-ref-idem-{i}");
            using var resp = await client.SendAsync(req);
            return resp.StatusCode;
        }).ToArray();

        var codes = await Task.WhenAll(tasks);
        Assert.DoesNotContain(codes, c => (int)c >= 500);
        var succeededHttp = codes.Count(c => c is HttpStatusCode.Created or HttpStatusCode.OK);
        Assert.Equal(5, succeededHttp);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var reloaded = await db.Payments.AsNoTracking().FirstAsync(p => p.PublicId == payment.PublicId);
        Assert.Equal(5000L, reloaded.RefundedMinorUnits);
        Assert.Equal(Domain.Enums.PaymentStatus.Refunded, reloaded.Status);
    }

    [Fact]
    public async Task ProviderWebhook_DuplicateEventIdUnderConcurrency_ShouldDeduplicateSafely()
    {
        const string eventId = "evt_conc_dedup_01";
        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            eventId,
            eventType = "payment.captured",
            providerReference = "mock_wh_conc_1",
            capturedMinorUnits = 2500L,
            occurredAtUtc = DateTimeOffset.UtcNow
        }, JsonOptions));

        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = MockProviderWebhookHandler.ComputeSignatureHex(TestMockWebhookSecret, ts, payloadBytes);

        var tasks = Enumerable.Range(0, 15).Select(async _ =>
        {
            using var client = _factory.CreateClient();
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/mock")
            {
                Content = new ByteArrayContent(payloadBytes)
            };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            req.Headers.Add(MockProviderWebhookHandler.SignatureHeaderName, $"t={ts},v1={sig}");
            using var resp = await client.SendAsync(req);
            return resp.StatusCode;
        }).ToArray();

        var codes = await Task.WhenAll(tasks);
        Assert.DoesNotContain(codes, c => (int)c >= 500);
        Assert.Contains(codes, c => c == HttpStatusCode.OK);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var count = await db.ProviderEvents.AsNoTracking().CountAsync(e => e.ProviderEventId == eventId);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ApiCredentialAuth_AfterRevocation_ShouldRejectImmediatelyDespiteCache()
    {
        using var merchant = CreateMerchantClient(_merchantKey);
        var okResp = await merchant.GetAsync("/api/v1/payments?pageSize=5");
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);

        // Revoke credential via Admin API (must invalidate immediately)
        using var admin = CreateAdminClient();
        var revokeResp = await admin.PostAsync($"/api/v1/admin/api-credentials/{_credentialPublicId}/revoke", content: null);
        revokeResp.EnsureSuccessStatusCode();

        var rejectedResp = await merchant.GetAsync("/api/v1/payments?pageSize=5");
        Assert.Equal(HttpStatusCode.Unauthorized, rejectedResp.StatusCode);
    }

    [Fact]
    public async Task PaymentsAndOutbox_ConcurrentWrites_ShouldMaintainPaginationAndSingleOutboxProcessing()
    {
        var createTasks = Enumerable.Range(0, 12).Select(async i =>
        {
            using var client = CreateMerchantClient(_merchantKey);
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
            {
                Content = JsonContent.Create(new CreatePaymentRequest(
                    1000 + i,
                    "USD",
                    MerchantReference: $"ORD-CONC-PAGE-{i:D2}",
                    CaptureImmediately: true))
            };
            req.Headers.Add("Idempotency-Key", $"conc-page-idem-{i}");
            var resp = await client.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            return (await resp.Content.ReadFromJsonAsync<PaymentDto>())!.PublicId;
        }).ToArray();

        var createdIds = (await Task.WhenAll(createTasks)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(12, createdIds.Count);

        // Verify cursor pagination collects every created ID with zero duplicates
        using var readClient = CreateMerchantClient(_merchantKey);
        var collectedIds = new List<string>();
        string? cursor = null;
        do
        {
            var url = cursor is null
                ? "/api/v1/payments?pageSize=5"
                : $"/api/v1/payments?pageSize=5&cursor={Uri.EscapeDataString(cursor)}";
            var page = (await readClient.GetFromJsonAsync<PagedResult<PaymentDto>>(url))!;
            collectedIds.AddRange(page.Items.Select(x => x.PublicId));
            cursor = page.HasMore ? page.NextCursor : null;
        } while (cursor is not null);

        Assert.Equal(createdIds.Count, collectedIds.Count);
        Assert.Equal(createdIds.Count, collectedIds.Distinct(StringComparer.Ordinal).Count());

        // Verify two concurrent OutboxProcessor workers claim and process without double-processing errors
        var workerTasks = Enumerable.Range(0, 2).Select(async _ =>
        {
            var processed = 0;
            while (true)
            {
                using var scope = _factory.Services.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<IOutboxProcessor>();
                var batch = await processor.ProcessBatchAsync(5);
                if (batch == 0) break;
                processed += batch;
            }
            return processed;
        }).ToArray();

        var counts = await Task.WhenAll(workerTasks);
        Assert.Equal(12, counts.Sum());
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
}

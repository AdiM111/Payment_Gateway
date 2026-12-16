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
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.API.IntegrationTests;

public sealed class AdminPaymentsIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase75-key-123456";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase75Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantAPublicId = string.Empty;
    private string _merchantBPublicId = string.Empty;
    private string _merchantAKey = string.Empty;
    private string _merchantBKey = string.Empty;
    private string _paymentA1PublicId = string.Empty;
    private string _paymentB1PublicId = string.Empty;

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
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync();
        }

        using var admin = CreateAdminClient();

        var mAResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase75 Alpha Merchant",
            ["USD", "EUR"],
            "mock"));
        var merchantA = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantAPublicId = merchantA.PublicId;

        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("A Key", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsRead,
                GatewayScopes.RefundsWrite
            ]));
        _merchantAKey = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase75 Beta Merchant",
            ["USD"],
            "mock"));
        var merchantB = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantBPublicId = merchantB.PublicId;

        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantB.PublicId}/credentials",
            new CreateApiCredentialRequest("B Key", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite
            ]));
        _merchantBKey = (await keyBResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        // Seed 2 payments for Merchant A (captured + refunded, plus authorized) and 1 for Merchant B
        using var clientA = CreateMerchantClient(_merchantAKey);
        var pA1 = await CreatePaymentAsync(clientA, 5000, "USD", "ALPHA-ORD-1", captureImmediately: true, "idem-a1");
        _paymentA1PublicId = pA1.PublicId;
        await CreateRefundAsync(clientA, _paymentA1PublicId, 1500, "Partial refund test", "idem-ref-a1");

        await CreatePaymentAsync(clientA, 1200, "EUR", "ALPHA-ORD-2", captureImmediately: false, "idem-a2");

        using var clientB = CreateMerchantClient(_merchantBKey);
        var pB1 = await CreatePaymentAsync(clientB, 9000, "USD", "BETA-ORD-1", captureImmediately: true, "idem-b1");
        _paymentB1PublicId = pB1.PublicId;
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AdminPaymentsAndTransactions_ShouldEnforceAuthAndSupportCrossMerchantFilteringPaginationAndDetails()
    {
        // Unauthenticated requests rejected with 401
        using var anon = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/transactions")).StatusCode);

        // Merchant bearer credential cannot call admin endpoints (AdminAuthenticationHandler rejects Bearer)
        using var merchantClient = CreateMerchantClient(_merchantAKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await merchantClient.GetAsync("/api/v1/admin/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await merchantClient.GetAsync("/api/v1/admin/transactions")).StatusCode);

        // Cross-merchant protection on merchant-scoped endpoint remains enforced
        Assert.Equal(HttpStatusCode.NotFound, (await merchantClient.GetAsync($"/api/v1/payments/{_paymentB1PublicId}")).StatusCode);

        using var admin = CreateAdminClient();

        // Cross-merchant paginated list (pageSize=2 -> 2 items + cursor -> 1 item on page 2)
        var page1 = await admin.GetFromJsonAsync<PagedResult<AdminPaymentSummaryDto>>("/api/v1/admin/payments?pageSize=2");
        Assert.NotNull(page1);
        Assert.Equal(2, page1!.Items.Count);
        Assert.True(page1.HasMore);
        Assert.NotNull(page1.NextCursor);

        var page2 = await admin.GetFromJsonAsync<PagedResult<AdminPaymentSummaryDto>>(
            $"/api/v1/admin/payments?pageSize=2&cursor={Uri.EscapeDataString(page1.NextCursor!)}");
        Assert.NotNull(page2);
        Assert.Single(page2!.Items);
        Assert.False(page2.HasMore);

        // Filter by Merchant A and currency EUR
        var eurFiltered = await admin.GetFromJsonAsync<PagedResult<AdminPaymentSummaryDto>>(
            $"/api/v1/admin/payments?merchantId={_merchantAPublicId}&currency=EUR");
        Assert.NotNull(eurFiltered);
        Assert.Single(eurFiltered!.Items);
        Assert.Equal("ALPHA-ORD-2", eurFiltered.Items.First().MerchantReference);

        // Sort by amount descending + amount range filter
        var sorted = await admin.GetFromJsonAsync<PagedResult<AdminPaymentSummaryDto>>(
            "/api/v1/admin/payments?minAmount=4000&sortBy=amount&sortDirection=desc");
        Assert.NotNull(sorted);
        Assert.Equal(2, sorted!.Items.Count);
        Assert.Equal(9000, sorted.Items.First().Amount);
        Assert.Equal("Phase75 Beta Merchant", sorted.Items.First().MerchantName);

        // Search by merchant reference
        var searchResult = await admin.GetFromJsonAsync<PagedResult<AdminPaymentSummaryDto>>(
            "/api/v1/admin/payments?search=BETA-ORD-1");
        Assert.NotNull(searchResult);
        Assert.Single(searchResult!.Items);
        Assert.Equal(_paymentB1PublicId, searchResult.Items.First().PublicId);

        // Payment details endpoint returns merchant metadata, safe idempotency metadata, refunds, attempts, and events
        var details = await admin.GetFromJsonAsync<AdminPaymentDetailsDto>(
            $"/api/v1/admin/payments/{_paymentA1PublicId}");
        Assert.NotNull(details);
        Assert.Equal(_merchantAPublicId, details!.MerchantPublicId);
        Assert.Equal("Phase75 Alpha Merchant", details.MerchantName);
        Assert.NotNull(details.Idempotency);
        Assert.NotEmpty(details.Attempts);
        Assert.Single(details.Refunds);
        Assert.Equal(1500, details.Refunds.First().Amount);
        Assert.NotEmpty(details.Events);

        // Unknown payment -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/v1/admin/payments/pay_does_not_exist")).StatusCode);

        // Admin transactions (PaymentAttempts across merchants)
        var txAll = await admin.GetFromJsonAsync<PagedResult<AdminTransactionDto>>(
            "/api/v1/admin/transactions?pageSize=10");
        Assert.NotNull(txAll);
        Assert.True(txAll!.Items.Count >= 3);

        var txBeta = await admin.GetFromJsonAsync<PagedResult<AdminTransactionDto>>(
            $"/api/v1/admin/transactions?merchantId={_merchantBPublicId}&status=Succeeded");
        Assert.NotNull(txBeta);
        Assert.Single(txBeta!.Items);
        Assert.Equal(_paymentB1PublicId, txBeta.Items.First().PaymentPublicId);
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

    private static async Task<PaymentDto> CreatePaymentAsync(
        HttpClient client,
        long amount,
        string currency,
        string merchantReference,
        bool captureImmediately,
        string idempotencyKey)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(
                amount,
                currency,
                merchantReference,
                CaptureImmediately: captureImmediately))
        };
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<PaymentDto>())!;
    }

    private static async Task CreateRefundAsync(
        HttpClient client,
        string paymentId,
        long amount,
        string reason,
        string idempotencyKey)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{paymentId}/refunds")
        {
            Content = JsonContent.Create(new CreateRefundRequest(amount, reason))
        };
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
    }
}

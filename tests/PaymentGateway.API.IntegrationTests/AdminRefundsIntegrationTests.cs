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

public sealed class AdminRefundsIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase76-key-123456";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase76Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantAPublicId = string.Empty;
    private string _merchantBPublicId = string.Empty;
    private string _merchantAKey = string.Empty;
    private string _merchantBKey = string.Empty;
    private string _paymentA1Id = string.Empty;
    private string _paymentA2Id = string.Empty;
    private string _paymentB1Id = string.Empty;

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
            "Phase76 Alpha Merchant",
            ["USD", "EUR"],
            "mock"));
        var merchantA = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantAPublicId = merchantA.PublicId;

        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("A Full", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsRead,
                GatewayScopes.RefundsWrite
            ]));
        _merchantAKey = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase76 Beta Merchant",
            ["USD"],
            "mock"));
        var merchantB = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantBPublicId = merchantB.PublicId;

        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantB.PublicId}/credentials",
            new CreateApiCredentialRequest("B Full", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsRead,
                GatewayScopes.RefundsWrite
            ]));
        _merchantBKey = (await keyBResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        using var clientA = CreateMerchantClient(_merchantAKey);
        _paymentA1Id = (await CreateCapturedPaymentAsync(clientA, 8000, "USD", "A1-ORD", "idem-p76-a1")).PublicId;
        _paymentA2Id = (await CreateCapturedPaymentAsync(clientA, 4000, "EUR", "A2-ORD", "idem-p76-a2")).PublicId;

        using var clientB = CreateMerchantClient(_merchantBKey);
        _paymentB1Id = (await CreateCapturedPaymentAsync(clientB, 5000, "USD", "B1-ORD", "idem-p76-b1")).PublicId;
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AdminRefundsWorkflow_ShouldEnforceSecuritySupportInitiationListingDetailsAndEdgeCases()
    {
        // Unauthenticated requests rejected (401)
        using var anon = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/refunds")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/refunds/ref_x")).StatusCode);

        // Merchant bearer key cannot access admin refund routes
        using var clientA = CreateMerchantClient(_merchantAKey);
        using var clientB = CreateMerchantClient(_merchantBKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await clientA.GetAsync("/api/v1/admin/refunds")).StatusCode);

        using var admin = CreateAdminClient();

        // 1. Admin initiates partial refund (3000 / 8000 USD) reusing Phase 5 IRefundService
        using var partialReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentA1Id}/refunds",
            "idem-adm-ref-1",
            new CreateRefundRequest(3000, "Customer partial return", "RMA-761"));
        var partialResp = await admin.SendAsync(partialReq);
        Assert.Equal(HttpStatusCode.Created, partialResp.StatusCode);
        var partialRefund = (await partialResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Succeeded", partialRefund.Status);
        Assert.Equal(3000, partialRefund.Amount);

        // 2. Replay same Idempotency-Key + same body returns replay header & same refund
        using var replayReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentA1Id}/refunds",
            "idem-adm-ref-1",
            new CreateRefundRequest(3000, "Customer partial return", "RMA-761"));
        var replayResp = await admin.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.Created, replayResp.StatusCode);
        Assert.Equal("true", replayResp.Headers.GetValues("X-Idempotent-Replay").Single());

        // 3. Same key + different amount -> 409 Conflict
        using var conflictReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentA1Id}/refunds",
            "idem-adm-ref-1",
            new CreateRefundRequest(3500, "Customer partial return", "RMA-761"));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(conflictReq)).StatusCode);

        // 4. Over-refund exceeding remaining 5000 USD -> 422 UnprocessableEntity
        using var overReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentA1Id}/refunds",
            "idem-adm-over",
            new CreateRefundRequest(6000, "Too much"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.SendAsync(overReq)).StatusCode);

        // 5. Full remaining refund (omitting Amount -> refunds 5000 USD)
        using var fullReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentA1Id}/refunds",
            "idem-adm-full",
            new CreateRefundRequest(null, "Close balance"));
        var fullResp = await admin.SendAsync(fullReq);
        Assert.Equal(HttpStatusCode.Created, fullResp.StatusCode);
        var fullRefund = (await fullResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal(5000, fullRefund.Amount);

        // 6. Provider pending outcome (202 Accepted) and failed outcome on other payments
        using var pendingReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentA2Id}/refunds",
            "idem-adm-pending",
            new CreateRefundRequest(1000, "mock_refund_pending review"));
        var pendingResp = await admin.SendAsync(pendingReq);
        Assert.Equal(HttpStatusCode.Accepted, pendingResp.StatusCode);
        var pendingRefund = (await pendingResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Pending", pendingRefund.Status);

        using var failedReq = CreateIdempotentPost(
            $"/api/v1/admin/payments/{_paymentB1Id}/refunds",
            "idem-adm-failed",
            new CreateRefundRequest(1500, "mock_refund_failed card closed"));
        var failedResp = await admin.SendAsync(failedReq);
        var failedRefund = (await failedResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Failed", failedRefund.Status);

        // 7. Merchant isolation: Merchant B cannot access Merchant A's refund via /api/v1/refunds/{id}
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/refunds/{partialRefund.PublicId}")).StatusCode);

        // 8. Admin cross-merchant GET /api/v1/admin/refunds listing + pagination + totalsByCurrency
        var page1 = await admin.GetFromJsonAsync<AdminRefundPageResult>("/api/v1/admin/refunds?pageSize=2");
        Assert.NotNull(page1);
        Assert.Equal(2, page1!.Items.Count);
        Assert.True(page1.HasMore);
        Assert.Equal(4, page1.TotalMatchingCount);
        Assert.Contains(page1.TotalsByCurrency, t => t.Currency == "USD" && t.SucceededAmountMinorUnits == 8000);

        var page2 = await admin.GetFromJsonAsync<AdminRefundPageResult>(
            $"/api/v1/admin/refunds?pageSize=2&cursor={Uri.EscapeDataString(page1.NextCursor!)}");
        Assert.NotNull(page2);
        Assert.Equal(2, page2!.Items.Count);
        Assert.False(page2.HasMore);

        // 9. Search, status filter, and merchant filter
        var failedOnly = await admin.GetFromJsonAsync<AdminRefundPageResult>(
            $"/api/v1/admin/refunds?status=Failed&merchantId={_merchantBPublicId}");
        Assert.NotNull(failedOnly);
        Assert.Single(failedOnly!.Items);
        Assert.Equal(failedRefund.PublicId, failedOnly.Items.First().PublicId);

        var searchByPayment = await admin.GetFromJsonAsync<AdminRefundPageResult>(
            $"/api/v1/admin/refunds?search={_paymentA2Id}");
        Assert.NotNull(searchByPayment);
        Assert.Single(searchByPayment!.Items);
        Assert.Equal(_merchantAPublicId, searchByPayment.Items.First().MerchantPublicId);

        // 10. Admin GET /api/v1/admin/refunds/{id} details + safe idempotency + events + 404
        var details = await admin.GetFromJsonAsync<AdminRefundDetailsDto>(
            $"/api/v1/admin/refunds/{partialRefund.PublicId}");
        Assert.NotNull(details);
        Assert.Equal(_paymentA1Id, details!.PaymentPublicId);
        Assert.Equal(8000, details.OriginalPaymentAmount);
        Assert.Equal("Phase76 Alpha Merchant", details.MerchantName);
        Assert.NotNull(details.Idempotency);
        Assert.NotEmpty(details.Events);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/v1/admin/refunds/ref_does_not_exist")).StatusCode);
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

    private static HttpRequestMessage CreateIdempotentPost(string url, string key, object payload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    private static async Task<PaymentDto> CreateCapturedPaymentAsync(
        HttpClient client,
        long amount,
        string currency,
        string merchantReference,
        string idempotencyKey)
    {
        using var req = CreateIdempotentPost(
            "/api/v1/payments",
            idempotencyKey,
            new CreatePaymentRequest(amount, currency, merchantReference, CaptureImmediately: true));
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<PaymentDto>())!;
    }
}

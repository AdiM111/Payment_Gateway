using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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

namespace PaymentGateway.API.IntegrationTests;

public sealed class RefundProcessingIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase5-key-987654";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase5Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantAKey = string.Empty;
    private string _merchantAPaymentsOnlyKey = string.Empty;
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
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync();
        }

        using var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);

        var mAResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase5 Merchant A",
            ["USD", "JPY"],
            "mock"));
        var merchantA = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest(
                "Full Access",
                [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite, GatewayScopes.RefundsRead, GatewayScopes.RefundsWrite]));
        _merchantAKey = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var keyAPayOnlyResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest(
                "Payments Only",
                [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite]));
        _merchantAPaymentsOnlyKey = (await keyAPayOnlyResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase5 Merchant B",
            ["USD"],
            "mock"));
        var merchantB = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantB.PublicId}/credentials",
            new CreateApiCredentialRequest(
                "Merchant B Full",
                [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite, GatewayScopes.RefundsRead, GatewayScopes.RefundsWrite]));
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
    public async Task FullRefund_ShouldTransitionPaymentToRefundedAndPreserveOriginalAmount()
    {
        using var client = CreateMerchantClient(_merchantAKey);
        var payment = await CreateCapturedPaymentAsync(client, 5000, "USD", "ORD-FULL-REF");

        // Omitted amount refunds full remaining refundable balance
        using var refundReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-full-ref-1",
            new CreateRefundRequest(Reason: "Order cancelled after capture"));
        var refundResp = await client.SendAsync(refundReq);

        Assert.Equal(HttpStatusCode.Created, refundResp.StatusCode);
        var refund = (await refundResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.StartsWith("ref_", refund.PublicId, StringComparison.Ordinal);
        Assert.Equal(5000, refund.Amount);
        Assert.Equal("USD", refund.Currency);
        Assert.Equal("Succeeded", refund.Status);
        Assert.True(refund.IsSimulatedProvider);

        var updatedPayment = await client.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}");
        Assert.NotNull(updatedPayment);
        Assert.Equal("Refunded", updatedPayment.Status);
        Assert.Equal(5000, updatedPayment.Amount);
        Assert.Equal(5000, updatedPayment.CapturedAmount);
        Assert.Equal(5000, updatedPayment.RefundedAmount);
    }

    [Fact]
    public async Task MultiplePartialRefunds_AndZeroDecimalJpy_ShouldTrackBalancesAccurately()
    {
        using var client = CreateMerchantClient(_merchantAKey);
        var payment = await CreateCapturedPaymentAsync(client, 1000, "JPY", "ORD-JPY-PARTIAL");

        // Partial 1: 400 JPY -> PartiallyRefunded
        using var r1Req = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-jpy-1",
            new CreateRefundRequest(400, "Item 1 return"));
        var r1Resp = await client.SendAsync(r1Req);
        Assert.Equal(HttpStatusCode.Created, r1Resp.StatusCode);

        var pAfter1 = (await client.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("PartiallyRefunded", pAfter1.Status);
        Assert.Equal(400, pAfter1.RefundedAmount);

        // Over-refund attempt: 601 JPY -> 422
        using var overReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-jpy-over",
            new CreateRefundRequest(601, "Too much"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(overReq)).StatusCode);

        // Partial 2: remaining 600 JPY -> Refunded
        using var r2Req = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-jpy-2",
            new CreateRefundRequest(600, "Item 2 return"));
        var r2Resp = await client.SendAsync(r2Req);
        Assert.Equal(HttpStatusCode.Created, r2Resp.StatusCode);

        var pAfter2 = (await client.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Refunded", pAfter2.Status);
        Assert.Equal(1000, pAfter2.RefundedAmount);

        // List refunds for payment (pagination)
        var listPage1 = await client.GetFromJsonAsync<PagedResult<RefundDto>>(
            $"/api/v1/payments/{payment.PublicId}/refunds?pageSize=1");
        Assert.NotNull(listPage1);
        Assert.Single(listPage1.Items);
        Assert.True(listPage1.HasMore);
        Assert.NotNull(listPage1.NextCursor);

        var listPage2 = await client.GetFromJsonAsync<PagedResult<RefundDto>>(
            $"/api/v1/payments/{payment.PublicId}/refunds?pageSize=1&cursor={Uri.EscapeDataString(listPage1.NextCursor!)}");
        Assert.NotNull(listPage2);
        Assert.Single(listPage2.Items);
        Assert.False(listPage2.HasMore);
    }

    [Fact]
    public async Task PendingAndFailedRefunds_ShouldReserveBalanceOnlyWhileActiveAndNotConsumeOnFailure()
    {
        using var client = CreateMerchantClient(_merchantAKey);
        var payment = await CreateCapturedPaymentAsync(client, 5000, "USD", "ORD-PEND-FAIL");

        // 1. Pending refund of 3000 -> 202 Accepted, Payment stays Captured!
        using var pendingReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-pend-1",
            new CreateRefundRequest(3000, "mock_refund_pending check"));
        var pendingResp = await client.SendAsync(pendingReq);
        Assert.Equal(HttpStatusCode.Accepted, pendingResp.StatusCode);
        var pendingRefund = (await pendingResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Pending", pendingRefund.Status);

        var paymentAfterPending = (await client.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("Captured", paymentAfterPending.Status);
        Assert.Equal(0, paymentAfterPending.RefundedAmount);

        // 2. Trying to refund 2500 while 3000 is Pending must fail (3000 + 2500 > 5000) -> 422
        using var exceedPendingReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-pend-exceed",
            new CreateRefundRequest(2500, "Exceeds remaining capacity"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(exceedPendingReq)).StatusCode);

        // 3. Failed refund of 2000 -> 201 Created with Failed status; must NOT consume remaining 2000!
        using var failReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-fail-1",
            new CreateRefundRequest(2000, "mock_refund_fail check"));
        var failResp = await client.SendAsync(failReq);
        Assert.Equal(HttpStatusCode.Created, failResp.StatusCode);
        Assert.Equal("Failed", (await failResp.Content.ReadFromJsonAsync<RefundDto>())!.Status);

        // 4. Subsequent succeeded refund of 2000 must succeed!
        using var successReq = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-after-fail-1",
            new CreateRefundRequest(2000, "Valid remaining refund"));
        var successResp = await client.SendAsync(successReq);
        Assert.Equal(HttpStatusCode.Created, successResp.StatusCode);
        Assert.Equal("Succeeded", (await successResp.Content.ReadFromJsonAsync<RefundDto>())!.Status);
    }

    [Fact]
    public async Task ConcurrentRefunds_WithDistinctKeys_ShouldPreventOverRefunding()
    {
        using var setupClient = CreateMerchantClient(_merchantAKey);
        var payment = await CreateCapturedPaymentAsync(setupClient, 10_000, "USD", "ORD-CONC-REF");

        using var c1 = CreateMerchantClient(_merchantAKey);
        using var c2 = CreateMerchantClient(_merchantAKey);
        using var r1 = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-conc-ref-1",
            new CreateRefundRequest(6000, "Concurrent 1"));
        using var r2 = CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/refunds",
            "idem-conc-ref-2",
            new CreateRefundRequest(6000, "Concurrent 2"));

        var responses = await Task.WhenAll(c1.SendAsync(r1), c2.SendAsync(r2));
        var codes = responses.Select(r => r.StatusCode).ToList();

        Assert.Single(codes, c => c == HttpStatusCode.Created);
        Assert.Single(codes, c => c == HttpStatusCode.UnprocessableEntity);

        var updated = (await setupClient.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}"))!;
        Assert.Equal("PartiallyRefunded", updated.Status);
        Assert.Equal(6000, updated.RefundedAmount);
    }

    [Fact]
    public async Task RefundIdempotencyTimeoutUnknownAndSecurityBoundaries_ShouldBeEnforced()
    {
        using var clientA = CreateMerchantClient(_merchantAKey);
        using var clientB = CreateMerchantClient(_merchantBKey);
        using var payOnlyClient = CreateMerchantClient(_merchantAPaymentsOnlyKey);

        // Uncaptured payment cannot be refunded -> 422
        using var authOnlyCreate = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-uncap-pay",
            new CreatePaymentRequest(3000, "USD", CaptureImmediately: false));
        var authOnlyPayment = (await (await clientA.SendAsync(authOnlyCreate)).Content.ReadFromJsonAsync<PaymentDto>())!;
        using var uncapRefundReq = CreateIdempotentPost(
            $"/api/v1/payments/{authOnlyPayment.PublicId}/refunds",
            "idem-uncap-ref",
            new CreateRefundRequest(1000));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clientA.SendAsync(uncapRefundReq)).StatusCode);

        var captured = await CreateCapturedPaymentAsync(clientA, 5000, "USD", "ORD-IDEM-SEC");

        // Insufficient scope (payments-only key lacks refunds:write / refunds:read) -> 403
        using var noScopeReq = CreateIdempotentPost(
            $"/api/v1/payments/{captured.PublicId}/refunds",
            "idem-noscope",
            new CreateRefundRequest(1000));
        Assert.Equal(HttpStatusCode.Forbidden, (await payOnlyClient.SendAsync(noScopeReq)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await payOnlyClient.GetAsync($"/api/v1/payments/{captured.PublicId}/refunds")).StatusCode);

        // Timeout -> 202 Processing + reconciliation outbox
        using var timeoutReq = CreateIdempotentPost(
            $"/api/v1/payments/{captured.PublicId}/refunds",
            "idem-ref-timeout",
            new CreateRefundRequest(1000, "mock_refund_timeout test"));
        var timeoutResp = await clientA.SendAsync(timeoutReq);
        Assert.Equal(HttpStatusCode.Accepted, timeoutResp.StatusCode);
        var timedOutRefund = (await timeoutResp.Content.ReadFromJsonAsync<RefundDto>())!;
        Assert.Equal("Processing", timedOutRefund.Status);

        // Idempotent replay of same key + same request -> 202 with X-Idempotent-Replay: true
        using var replayReq = CreateIdempotentPost(
            $"/api/v1/payments/{captured.PublicId}/refunds",
            "idem-ref-timeout",
            new CreateRefundRequest(1000, "mock_refund_timeout test"));
        var replayResp = await clientA.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        Assert.Equal("true", replayResp.Headers.GetValues("X-Idempotent-Replay").Single());

        // Same key + different amount -> 409 Conflict
        using var mismatchReq = CreateIdempotentPost(
            $"/api/v1/payments/{captured.PublicId}/refunds",
            "idem-ref-timeout",
            new CreateRefundRequest(1500, "mock_refund_timeout test"));
        Assert.Equal(HttpStatusCode.Conflict, (await clientA.SendAsync(mismatchReq)).StatusCode);

        // Cross-merchant refund access -> 404 Not Found
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/refunds/{timedOutRefund.PublicId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/payments/{captured.PublicId}/refunds")).StatusCode);

        // Swagger includes refund routes
        using var anonClient = _factory.CreateClient();
        var swaggerJson = await anonClient.GetStringAsync("/swagger/v1/swagger.json");
        var paths = JsonDocument.Parse(swaggerJson).RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/payments/{paymentId}/refunds", out _));
        Assert.True(paths.TryGetProperty("/api/v1/refunds/{refundId}", out _));
    }

    private async Task<PaymentDto> CreateCapturedPaymentAsync(
        HttpClient client,
        long amount,
        string currency,
        string merchantReference)
    {
        using var req = CreateIdempotentPost(
            "/api/v1/payments",
            $"idem-cap-{merchantReference}-{Guid.NewGuid():N}",
            new CreatePaymentRequest(amount, currency, MerchantReference: merchantReference, CaptureImmediately: true));
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        var payment = (await resp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Captured", payment.Status);
        return payment;
    }

    private HttpClient CreateMerchantClient(string apiKey)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }

    private static HttpRequestMessage CreateIdempotentPost(string url, string idempotencyKey, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }
}

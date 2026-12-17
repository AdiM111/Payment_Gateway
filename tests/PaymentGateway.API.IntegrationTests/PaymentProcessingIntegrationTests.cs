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
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.API.IntegrationTests;

public sealed class PaymentProcessingIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase4-key-987654";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase4Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantAKey = string.Empty;
    private string _merchantAReadOnlyKey = string.Empty;
    private string _merchantAPublicId = string.Empty;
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
            "Phase4 Merchant A",
            ["USD", "EUR"],
            "mock",
            MaxPaymentAmountMinorUnits: 100_000,
            AllowedReturnDomains: ["merchant-a.example.com"]));
        var merchantA = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        _merchantAPublicId = merchantA.PublicId;

        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("Full Payments", [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite]));
        _merchantAKey = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var keyAReadResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("Read Only", [GatewayScopes.PaymentsRead]));
        _merchantAReadOnlyKey = (await keyAReadResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase4 Merchant B",
            ["USD"],
            "mock"));
        var merchantB = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantB.PublicId}/credentials",
            new CreateApiCredentialRequest("Merchant B Full", [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite]));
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
    public async Task CreatePayment_ValidationAndSecurityGuards_ShouldEnforceAllChecks()
    {
        // Unauthorized
        using var unauthClient = _factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await unauthClient.PostAsJsonAsync("/api/v1/payments", new CreatePaymentRequest(1000, "USD"))).StatusCode);

        // Insufficient scope (payments:read cannot write)
        using var readOnlyClient = CreateMerchantClient(_merchantAReadOnlyKey);
        using var scopeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(1000, "USD"))
        };
        scopeReq.Headers.Add("Idempotency-Key", "idem-scope-test");
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnlyClient.SendAsync(scopeReq)).StatusCode);

        using var client = CreateMerchantClient(_merchantAKey);

        // Missing Idempotency-Key -> 422
        var missingKeyResp = await client.PostAsJsonAsync("/api/v1/payments", new CreatePaymentRequest(1000, "USD"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingKeyResp.StatusCode);

        // Invalid amount -> 400
        using var badAmountReq = CreateIdempotentPost("/api/v1/payments", "idem-bad-amt", new CreatePaymentRequest(0, "USD"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badAmountReq)).StatusCode);

        // Unsupported currency -> 400
        using var badCurrReq = CreateIdempotentPost("/api/v1/payments", "idem-bad-cur", new CreatePaymentRequest(1000, "ZZZ"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badCurrReq)).StatusCode);

        // Currency not allowed for merchant -> 422
        using var disallowedCurrReq = CreateIdempotentPost("/api/v1/payments", "idem-disallowed-cur", new CreatePaymentRequest(1000, "JPY"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(disallowedCurrReq)).StatusCode);

        // Exceeds merchant limit -> 422
        using var limitReq = CreateIdempotentPost("/api/v1/payments", "idem-limit", new CreatePaymentRequest(250_000, "USD"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(limitReq)).StatusCode);

        // Unapproved ReturnUrl domain (open redirect defense) -> 422
        using var badReturnReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-bad-return",
            new CreatePaymentRequest(1000, "USD", ReturnUrl: "https://evil.example.net/steal"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(badReturnReq)).StatusCode);
    }

    [Fact]
    public async Task CreatePayment_IdempotencyReplayPayloadMismatchAndConcurrentDuplicates_ShouldBeHandledAtomically()
    {
        using var client = CreateMerchantClient(_merchantAKey);
        var payload = new CreatePaymentRequest(
            4200,
            "USD",
            MerchantReference: "ORD-IDEM-1",
            Description: "Idempotency test",
            ReturnUrl: "https://merchant-a.example.com/done",
            Metadata: new Dictionary<string, string> { ["cartId"] = "c1" });

        // 1. Initial create
        using var req1 = CreateIdempotentPost("/api/v1/payments", "idem-replay-key-1", payload);
        var resp1 = await client.SendAsync(req1);
        Assert.Equal(HttpStatusCode.Created, resp1.StatusCode);
        var payment1 = (await resp1.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", payment1.Status);
        Assert.True(payment1.IsSimulatedProvider);

        // 2. Replay same key + same request -> returns same payment and X-Idempotent-Replay: true
        using var req2 = CreateIdempotentPost("/api/v1/payments", "idem-replay-key-1", payload);
        var resp2 = await client.SendAsync(req2);
        Assert.Equal(HttpStatusCode.Created, resp2.StatusCode);
        Assert.True(resp2.Headers.TryGetValues("X-Idempotent-Replay", out var replayHeader));
        Assert.Equal("true", replayHeader.Single());
        var payment2 = (await resp2.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal(payment1.PublicId, payment2.PublicId);

        // 3. Same key + different payload -> 409 Conflict
        using var req3 = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-replay-key-1",
            payload with { Amount = 9999 });
        var resp3 = await client.SendAsync(req3);
        Assert.Equal(HttpStatusCode.Conflict, resp3.StatusCode);

        // 4. Concurrent duplicate requests -> only ONE Payment row created in SQL Server
        var concurrentPayload = new CreatePaymentRequest(1500, "USD", MerchantReference: "ORD-CONCURRENT-1");
        using var client1 = CreateMerchantClient(_merchantAKey);
        using var client2 = CreateMerchantClient(_merchantAKey);
        using var cReq1 = CreateIdempotentPost("/api/v1/payments", "idem-concurrent-key", concurrentPayload);
        using var cReq2 = CreateIdempotentPost("/api/v1/payments", "idem-concurrent-key", concurrentPayload);

        var responses = await Task.WhenAll(client1.SendAsync(cReq1), client2.SendAsync(cReq2));
        Assert.All(responses, r => Assert.NotEqual(HttpStatusCode.InternalServerError, r.StatusCode));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var matchingPayments = await db.Payments.CountAsync(p => p.MerchantReference == "ORD-CONCURRENT-1");
        Assert.Equal(1, matchingPayments);
    }

    [Fact]
    public async Task PaymentLifecycle_AuthorizeCaptureDuplicateCaptureAndCancel_ShouldEnforceStateMachine()
    {
        using var client = CreateMerchantClient(_merchantAKey);

        // Create payment in RequiresAction state (202 Accepted)
        using var createReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-lifecycle-create",
            new CreatePaymentRequest(5000, "USD", MerchantReference: "ORD-mock_action-1"));
        var createResp = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Accepted, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("RequiresAction", created.Status);
        Assert.False(string.IsNullOrWhiteSpace(created.NextActionUrl));

        // Authorize -> 200 OK, Authorized
        using var authReq = CreateIdempotentPost($"/api/v1/payments/{created.PublicId}/authorize", "idem-lifecycle-auth", new { });
        var authResp = await client.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, authResp.StatusCode);
        var authorized = (await authResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", authorized.Status);

        // Capture partial 3000 -> 200 OK, Captured
        using var capReq = CreateIdempotentPost(
            $"/api/v1/payments/{created.PublicId}/capture",
            "idem-lifecycle-cap-1",
            new CapturePaymentRequest(3000));
        var capResp = await client.SendAsync(capReq);
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
        var captured = (await capResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Captured", captured.Status);
        Assert.Equal(3000, captured.CapturedAmount);

        // Duplicate capture with a new Idempotency-Key -> 422
        using var dupCapReq = CreateIdempotentPost(
            $"/api/v1/payments/{created.PublicId}/capture",
            "idem-lifecycle-cap-2",
            new CapturePaymentRequest(2000));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(dupCapReq)).StatusCode);

        // Create second payment and cancel it
        using var create2Req = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-cancel-create",
            new CreatePaymentRequest(2000, "EUR", MerchantReference: "ORD-CANCEL-1"));
        var p2 = (await (await client.SendAsync(create2Req)).Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", p2.Status);

        using var cancelReq = CreateIdempotentPost(
            $"/api/v1/payments/{p2.PublicId}/cancel",
            "idem-cancel-1",
            new CancelPaymentRequest("Customer changed mind"));
        var cancelResp = await client.SendAsync(cancelReq);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancelled = (await cancelResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Cancelled", cancelled.Status);

        // Repeated cancel with new key -> 422
        using var repeatCancelReq = CreateIdempotentPost(
            $"/api/v1/payments/{p2.PublicId}/cancel",
            "idem-cancel-2",
            new CancelPaymentRequest("Retry"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(repeatCancelReq)).StatusCode);
    }

    [Fact]
    public async Task ProviderOutcomes_DeclinePendingTimeoutAndUnknown_ShouldPersistAttemptsAndOutboxSafely()
    {
        using var client = CreateMerchantClient(_merchantAKey);

        // Declined
        using var decReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-outcome-decline",
            new CreatePaymentRequest(1200, "USD", MerchantReference: "ORD-mock_decline-1"));
        var decResp = await client.SendAsync(decReq);
        Assert.Equal(HttpStatusCode.Created, decResp.StatusCode);
        var declined = (await decResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Failed", declined.Status);
        Assert.Equal("card_declined", declined.FailureCode);

        // Pending -> 202 Processing
        using var pendReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-outcome-pending",
            new CreatePaymentRequest(1200, "USD", MerchantReference: "ORD-mock_pending-1"));
        var pendResp = await client.SendAsync(pendReq);
        Assert.Equal(HttpStatusCode.Accepted, pendResp.StatusCode);
        Assert.Equal("Processing", (await pendResp.Content.ReadFromJsonAsync<PaymentDto>())!.Status);

        // Timeout -> 202 Processing + Unknown Attempt + Outbox reconciliation event
        using var timeoutReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-outcome-timeout",
            new CreatePaymentRequest(1200, "USD", MerchantReference: "ORD-mock_timeout-1"));
        var timeoutResp = await client.SendAsync(timeoutReq);
        Assert.Equal(HttpStatusCode.Accepted, timeoutResp.StatusCode);
        var timedOut = (await timeoutResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Processing", timedOut.Status);
        Assert.Equal("Unknown", timedOut.Attempts.Single().Status);

        // Unknown -> 202 Processing + Unknown Attempt
        using var unknownReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-outcome-unknown",
            new CreatePaymentRequest(1200, "USD", MerchantReference: "ORD-mock_unknown-1"));
        var unknownResp = await client.SendAsync(unknownReq);
        Assert.Equal(HttpStatusCode.Accepted, unknownResp.StatusCode);
        var unknown = (await unknownResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Processing", unknown.Status);
        Assert.Equal("Unknown", unknown.Attempts.Single().Status);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var reconOutboxCount = await db.OutboxMessages
            .CountAsync(o => o.EventType == "payment.reconciliation_required");
        Assert.True(reconOutboxCount >= 2);
    }

    [Fact]
    public async Task RetrievalFilteringMerchantIsolationAndInactiveMerchant_ShouldBeEnforced()
    {
        using var clientA = CreateMerchantClient(_merchantAKey);
        using var clientB = CreateMerchantClient(_merchantBKey);

        using var createAReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-iso-a",
            new CreatePaymentRequest(1900, "USD", MerchantReference: "ISO-REF-A"));
        var paymentA = (await (await clientA.SendAsync(createAReq)).Content.ReadFromJsonAsync<PaymentDto>())!;

        using var createBReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-iso-b",
            new CreatePaymentRequest(2900, "USD", MerchantReference: "ISO-REF-B"));
        var paymentB = (await (await clientB.SendAsync(createBReq)).Content.ReadFromJsonAsync<PaymentDto>())!;

        // Cross-merchant lookup must return 404 Not Found
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/payments/{paymentB.PublicId}")).StatusCode);

        // Merchant A list must contain only Merchant A payments and support MerchantReference filtering
        var filtered = await clientA.GetFromJsonAsync<PagedResult<PaymentDto>>(
            "/api/v1/payments?status=Authorized&merchantReference=ISO-REF-A");
        Assert.NotNull(filtered);
        var item = Assert.Single(filtered.Items);
        Assert.Equal(paymentA.PublicId, item.PublicId);

        // Deactivate Merchant A -> payment creation rejected (401 on auth because merchant inactive)
        using var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        await admin.PostAsync($"/api/v1/admin/merchants/{_merchantAPublicId}/deactivate", null);

        using var inactiveReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-inactive-a",
            new CreatePaymentRequest(1000, "USD"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await clientA.SendAsync(inactiveReq)).StatusCode);
    }

    [Fact]
    public async Task SwaggerDocument_ShouldDocumentAllPaymentEndpoints()
    {
        using var client = _factory.CreateClient();
        var json = await client.GetStringAsync("/swagger/v1/swagger.json");
        var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/v1/payments", out _));
        Assert.True(paths.TryGetProperty("/api/v1/payments/{paymentId}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/payments/{paymentId}/authorize", out _));
        Assert.True(paths.TryGetProperty("/api/v1/payments/{paymentId}/capture", out _));
        Assert.True(paths.TryGetProperty("/api/v1/payments/{paymentId}/cancel", out _));
    }

    [Fact]
    public async Task ConcurrentCaptureRequests_AndExpiredIdempotencyPruning_ShouldPreserveFinancialConsistency()
    {
        using var client = CreateMerchantClient(_merchantAKey);

        using var createReq = CreateIdempotentPost(
            "/api/v1/payments",
            "idem-conc-create-1",
            new CreatePaymentRequest(3500, "USD", MerchantReference: "CONC-CAP-1", CaptureImmediately: false));
        var createResp = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var payment = (await createResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("Authorized", payment.Status);

        // Fire two concurrent capture calls with DISTINCT idempotency keys against the same Authorized payment
        var captureTask1 = client.SendAsync(CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/capture",
            "idem-conc-cap-1",
            new CapturePaymentRequest()));

        var captureTask2 = client.SendAsync(CreateIdempotentPost(
            $"/api/v1/payments/{payment.PublicId}/capture",
            "idem-conc-cap-2",
            new CapturePaymentRequest()));

        var responses = await Task.WhenAll(captureTask1, captureTask2);
        var statuses = responses.Select(r => r.StatusCode).ToArray();

        Assert.Single(statuses, s => s == HttpStatusCode.OK);
        Assert.Single(statuses, s => s is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity);

        var latest = await client.GetFromJsonAsync<PaymentDto>($"/api/v1/payments/{payment.PublicId}");
        Assert.NotNull(latest);
        Assert.Equal("Captured", latest!.Status);
        Assert.Equal(3500, latest.CapturedAmount);
        Assert.Single(latest.Attempts, a => a.Operation == "Capture" && a.Status == "Succeeded");

        // Verify bounded expired idempotency cleanup removes expired records while preserving active ones
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var idempotency = scope.ServiceProvider.GetRequiredService<PaymentGateway.Application.Interfaces.IIdempotencyService>();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE IdempotencyRecords SET ExpiresAtUtc = {DateTimeOffset.UtcNow.AddMinutes(-10)} WHERE ResponseResourceId = {payment.PublicId} AND Operation = 'create_payment'");

        var pruned = await idempotency.PruneExpiredAsync(100);
        Assert.True(pruned >= 1);
        Assert.True(await db.IdempotencyRecords.AnyAsync(r => r.ResponseResourceId == payment.PublicId && r.Operation.StartsWith("capture:")));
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

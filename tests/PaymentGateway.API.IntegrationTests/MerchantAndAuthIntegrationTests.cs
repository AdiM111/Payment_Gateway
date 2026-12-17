using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.API.IntegrationTests;

public sealed class MerchantAndAuthIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-provisioning-key-987654";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase3Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        _connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<PaymentGatewayDbContext>>();
                    services.AddDbContext<PaymentGatewayDbContext>(options =>
                        options.UseSqlServer(_connectionString, sql =>
                            sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName)));

                    services.PostConfigure<PaymentGateway.API.Security.AdminAuthOptions>(options =>
                    {
                        options.Enabled = true;
                        options.AllowStaticProvisioningKey = true;
                        options.RequireMfaInProduction = true;
                        options.ProvisioningKey = TestAdminKey;
                    });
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
    public async Task AdminEndpoints_WithoutAdminKey_ShouldReturnUnauthorized()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/admin/merchants");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MerchantCrud_DuplicateRejection_AndActivationLifecycle_ShouldWorkWithAuditTrail()
    {
        using var adminClient = CreateAdminClient();

        // 1. Create merchant
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("Alpha Commerce", ["USD", "EUR"], "mock"));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var created = await createResp.Content.ReadFromJsonAsync<MerchantDto>();
        Assert.NotNull(created);
        Assert.StartsWith("mrc_", created.PublicId, StringComparison.Ordinal);
        Assert.Equal("Active", created.Status);

        // 2. Duplicate merchant name -> 409 Conflict
        var dupResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("alpha commerce", ["USD"]));
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // 3. List paginated & get by ID
        var listResp = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>("/api/v1/admin/merchants?pageSize=10");
        Assert.NotNull(listResp);
        Assert.Contains(listResp.Items, m => m.PublicId == created.PublicId);

        var getResp = await adminClient.GetFromJsonAsync<MerchantDto>($"/api/v1/admin/merchants/{created.PublicId}");
        Assert.NotNull(getResp);
        Assert.Equal("Alpha Commerce", getResp.Name);

        // 4. Update merchant
        var updateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/merchants/{created.PublicId}",
            new UpdateMerchantRequest("Alpha Commerce Global", ["USD", "GBP"], "mock"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<MerchantDto>();
        Assert.Equal("Alpha Commerce Global", updated!.Name);
        Assert.Contains("GBP", updated.AllowedCurrencies);

        // 5. Deactivate and reactivate
        var deactivateResp = await adminClient.PostAsync($"/api/v1/admin/merchants/{created.PublicId}/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivateResp.StatusCode);
        var suspended = await deactivateResp.Content.ReadFromJsonAsync<MerchantDto>();
        Assert.Equal("Suspended", suspended!.Status);

        var activateResp = await adminClient.PostAsync($"/api/v1/admin/merchants/{created.PublicId}/activate", null);
        Assert.Equal(HttpStatusCode.OK, activateResp.StatusCode);
        var reactivated = await activateResp.Content.ReadFromJsonAsync<MerchantDto>();
        Assert.Equal("Active", reactivated!.Status);

        // 6. Verify audit trail recorded privileged operations
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var auditActions = await db.AuditEntries
            .Where(a => a.ResourceId == created.PublicId)
            .Select(a => a.Action)
            .ToListAsync();

        Assert.Contains("merchant.created", auditActions);
        Assert.Contains("merchant.updated", auditActions);
        Assert.Contains("merchant.deactivated", auditActions);
        Assert.Contains("merchant.activated", auditActions);
    }

    [Fact]
    public async Task ApiCredential_AuthScopesIsolationRotationRevocationExpiryAndInactiveMerchant_ShouldEnforceSecurityBoundaries()
    {
        using var adminClient = CreateAdminClient();

        // Provision Merchant A & Merchant B
        var merchantAResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("Merchant A", ["USD"]));
        var merchantA = (await merchantAResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var merchantBResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("Merchant B", ["USD"]));
        var merchantB = (await merchantBResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        // Generate credential for Merchant A with ONLY webhooks:read (lacks payments:read)
        var limitedKeyResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("Webhook Reader", [GatewayScopes.WebhooksRead]));
        var limitedKeyBody = await limitedKeyResp.Content.ReadAsStringAsync();
        Assert.True(
            limitedKeyResp.StatusCode == HttpStatusCode.Created,
            $"Expected 201 Created but got {(int)limitedKeyResp.StatusCode}: {limitedKeyBody}");
        var limitedCred = JsonSerializer.Deserialize<CreatedApiCredentialDto>(
            limitedKeyBody,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        // Generate credential for Merchant A with payments:read
        var paymentsKeyResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest("Payments Reader", [GatewayScopes.PaymentsRead]));
        var paymentsCred = (await paymentsKeyResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;

        // Metadata listing must NEVER expose plaintext key or hash
        var metadataJson = await adminClient.GetStringAsync($"/api/v1/admin/merchants/{merchantA.PublicId}/credentials");
        Assert.DoesNotContain(paymentsCred.PlaintextApiKey, metadataJson, StringComparison.Ordinal);
        Assert.DoesNotContain("pbkdf2-sha512", metadataJson, StringComparison.Ordinal);

        // Merchant API key MUST NOT work on admin endpoints
        using var merchantClientOnAdmin = _factory.CreateClient();
        merchantClientOnAdmin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", paymentsCred.PlaintextApiKey);
        var adminAttempt = await merchantClientOnAdmin.GetAsync("/api/v1/admin/merchants");
        Assert.Equal(HttpStatusCode.Unauthorized, adminAttempt.StatusCode);

        // Invalid API key -> 401
        using var invalidClient = _factory.CreateClient();
        invalidClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "pg_test_000000000000.invalidsecretvalue1234567890");
        Assert.Equal(HttpStatusCode.Unauthorized, (await invalidClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        // Insufficient scope -> /me succeeds (200), /credentials requiring payments:read returns 403
        using var limitedClient = _factory.CreateClient();
        limitedClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", limitedCred.PlaintextApiKey);
        Assert.Equal(HttpStatusCode.OK, (await limitedClient.GetAsync("/api/v1/merchant/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedClient.GetAsync("/api/v1/merchant/credentials")).StatusCode);

        // Valid scope + Merchant Isolation: own tenant returns 200, Merchant B returns 403
        using var validClient = _factory.CreateClient();
        validClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", paymentsCred.PlaintextApiKey);

        var ownTenantResp = await validClient.GetAsync($"/api/v1/merchant/tenants/{merchantA.PublicId}");
        Assert.Equal(HttpStatusCode.OK, ownTenantResp.StatusCode);

        var crossTenantResp = await validClient.GetAsync($"/api/v1/merchant/tenants/{merchantB.PublicId}");
        Assert.Equal(HttpStatusCode.Forbidden, crossTenantResp.StatusCode);

        // Rotate credential -> old key immediately rejected (401), new key works (200)
        var rotateResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/credentials/{paymentsCred.Credential.PublicId}/rotate",
            new RotateApiCredentialRequest("Rotated Payments Reader", [GatewayScopes.PaymentsRead]));
        Assert.Equal(HttpStatusCode.OK, rotateResp.StatusCode);
        var rotatedCred = (await rotateResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;

        Assert.NotEqual(paymentsCred.PlaintextApiKey, rotatedCred.PlaintextApiKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await validClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        using var rotatedClient = _factory.CreateClient();
        rotatedClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rotatedCred.PlaintextApiKey);
        Assert.Equal(HttpStatusCode.OK, (await rotatedClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        // Deactivate Merchant A -> active key must fail with 401
        await adminClient.PostAsync($"/api/v1/admin/merchants/{merchantA.PublicId}/deactivate", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rotatedClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        // Reactivate Merchant A -> key works again, then revoke -> 401
        await adminClient.PostAsync($"/api/v1/admin/merchants/{merchantA.PublicId}/activate", null);
        Assert.Equal(HttpStatusCode.OK, (await rotatedClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        var revokeResp = await adminClient.PostAsync(
            $"/api/v1/admin/credentials/{rotatedCred.Credential.PublicId}/revoke",
            null);
        Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rotatedClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        // Expired credential -> insert/expire directly in DB and verify 401
        var expiringResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchantA.PublicId}/credentials",
            new CreateApiCredentialRequest(
                "Expiring Key",
                [GatewayScopes.PaymentsRead],
                DateTimeOffset.UtcNow.AddHours(1)));
        var expiringCred = (await expiringResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE ApiCredentials SET ExpiresAtUtc = {DateTimeOffset.UtcNow.AddMinutes(-5)} WHERE PublicId = {expiringCred.Credential.PublicId}");
        }

        using var expiredClient = _factory.CreateClient();
        expiredClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", expiringCred.PlaintextApiKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredClient.GetAsync("/api/v1/merchant/me")).StatusCode);
    }

    [Fact]
    public async Task SwaggerDocument_ShouldIncludeSecuritySchemesAndAdminMerchantRoutes()
    {
        using var client = _factory.CreateClient();

        var swaggerJson = await client.GetStringAsync("/swagger/v1/swagger.json");
        var doc = JsonDocument.Parse(swaggerJson);

        var securitySchemes = doc.RootElement.GetProperty("components").GetProperty("securitySchemes");
        Assert.True(securitySchemes.TryGetProperty("Bearer", out _));
        Assert.True(securitySchemes.TryGetProperty("AdminKey", out _));

        var paths = doc.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/admin/merchants", out _));
        Assert.True(paths.TryGetProperty("/api/v1/admin/merchants/{id}/payments/summary", out _));
        Assert.True(paths.TryGetProperty("/api/v1/merchant/me", out _));
    }

    [Fact]
    public async Task Merchants_ProfileDto_ServerSideSearchStatusDateSortPagination_AndPaymentSummary_ShouldWorkEndToEnd()
    {
        using var adminClient = CreateAdminClient();

        // 1. Create merchants with complete business profile metadata
        var m1Resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest(
                "Atlas Retail Group",
                ["USD", "EUR"],
                "mock",
                250_000,
                ["checkout.atlas.test"],
                "Alice Morgan",
                "alice@atlasretail.test",
                "+1 415-555-0101",
                "500 Howard St, San Francisco, CA",
                "Retail"));
        Assert.Equal(HttpStatusCode.Created, m1Resp.StatusCode);
        var m1 = (await m1Resp.Content.ReadFromJsonAsync<MerchantDto>())!;
        Assert.Equal("Alice Morgan", m1.ContactPerson);
        Assert.Equal("alice@atlasretail.test", m1.Email);
        Assert.Equal("+1 415-555-0101", m1.Phone);
        Assert.Equal("500 Howard St, San Francisco, CA", m1.BusinessAddress);
        Assert.Equal("Retail", m1.BusinessType);

        var m2Resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest(
                "Beacon Cloud SaaS",
                ["USD", "INR"],
                "mock",
                null,
                null,
                "Bharat Nair",
                "bharat@beaconcloud.test",
                "+91 98200 12345",
                "Indiranagar, Bengaluru",
                "SaaS"));
        Assert.Equal(HttpStatusCode.Created, m2Resp.StatusCode);
        var m2 = (await m2Resp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var m3Resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest(
                "Crest Logistics",
                ["EUR"],
                "mock",
                null,
                null,
                "Clara Chen",
                "clara@crestlogistics.test",
                "+44 20 7946 0011",
                "10 Bishopsgate, London",
                "Logistics"));
        Assert.Equal(HttpStatusCode.Created, m3Resp.StatusCode);
        var m3 = (await m3Resp.Content.ReadFromJsonAsync<MerchantDto>())!;

        // Update m2 profile & suspend m3 so statuses and UpdatedAtUtc differ
        var updateM2Resp = await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/merchants/{m2.PublicId}",
            new UpdateMerchantRequest(
                "Beacon Cloud SaaS",
                ["USD", "INR"],
                "mock",
                500_000,
                null,
                "Bharat Nair",
                "finance@beaconcloud.test",
                "+91 98200 99999",
                "Koramangala, Bengaluru",
                "Enterprise SaaS"));
        Assert.Equal(HttpStatusCode.OK, updateM2Resp.StatusCode);
        var updatedM2 = (await updateM2Resp.Content.ReadFromJsonAsync<MerchantDto>())!;
        Assert.Equal("finance@beaconcloud.test", updatedM2.Email);
        Assert.Equal("Enterprise SaaS", updatedM2.BusinessType);
        Assert.NotNull(updatedM2.UpdatedAtUtc);

        await adminClient.PostAsync($"/api/v1/admin/merchants/{m3.PublicId}/deactivate", null);

        // Adjust CreatedAtUtc timestamps in SQL to verify deterministic UTC date filtering across distinct days
        var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var t3 = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Merchants SET CreatedAtUtc = {t1} WHERE PublicId = {m1.PublicId}");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Merchants SET CreatedAtUtc = {t2} WHERE PublicId = {m2.PublicId}");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Merchants SET CreatedAtUtc = {t3} WHERE PublicId = {m3.PublicId}");
        }

        // 2. Server-side search by Email, ContactPerson, Phone, PublicId across ALL pages
        var byEmail = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?pageSize=1&search=finance%40beaconcloud.test");
        Assert.Single(byEmail!.Items);
        Assert.Equal(m2.PublicId, byEmail.Items.First().PublicId);

        var byContact = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?pageSize=1&search=Clara%20Chen");
        Assert.Single(byContact!.Items);
        Assert.Equal(m3.PublicId, byContact.Items.First().PublicId);

        var byPhone = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?pageSize=1&search=415-555-0101");
        Assert.Single(byPhone!.Items);
        Assert.Equal(m1.PublicId, byPhone.Items.First().PublicId);

        var byPublicId = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            $"/api/v1/admin/merchants?pageSize=1&search={Uri.EscapeDataString(m2.PublicId)}");
        Assert.Single(byPublicId!.Items);
        Assert.Equal(m2.PublicId, byPublicId.Items.First().PublicId);

        // 3. Server-side status filtering & invalid status rejection
        var activeOnly = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?status=Active&sortBy=Name&sortDirection=asc");
        Assert.Equal([m1.PublicId, m2.PublicId], activeOnly!.Items.Select(m => m.PublicId));

        var suspendedOnly = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?status=Suspended");
        Assert.Single(suspendedOnly!.Items);
        Assert.Equal(m3.PublicId, suspendedOnly.Items.First().PublicId);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync("/api/v1/admin/merchants?status=NotAStatus")).StatusCode);

        // 4. Server-side UTC date filtering & invalid range rejection
        var midRange = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?fromUtc=2026-12-03T00:00:00Z&toUtc=2026-12-08T23:59:59Z");
        Assert.Single(midRange!.Items);
        Assert.Equal(m2.PublicId, midRange.Items.First().PublicId);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync(
                "/api/v1/admin/merchants?fromUtc=2026-12-10T00:00:00Z&toUtc=2026-12-01T00:00:00Z")).StatusCode);

        // 5. Server-side sorting + cursor pagination across filtered set (no duplicates, no skips)
        var sortedPage1 = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            "/api/v1/admin/merchants?pageSize=2&sortBy=Name&sortDirection=desc");
        Assert.NotNull(sortedPage1);
        Assert.Equal(2, sortedPage1!.Items.Count);
        Assert.True(sortedPage1.HasMore);
        Assert.NotNull(sortedPage1.NextCursor);
        Assert.Equal([m3.PublicId, m2.PublicId], sortedPage1.Items.Select(m => m.PublicId));

        var sortedPage2 = await adminClient.GetFromJsonAsync<PagedResult<MerchantDto>>(
            $"/api/v1/admin/merchants?pageSize=2&sortBy=Name&sortDirection=desc&cursor={Uri.EscapeDataString(sortedPage1.NextCursor!)}");
        Assert.NotNull(sortedPage2);
        Assert.Single(sortedPage2!.Items);
        Assert.False(sortedPage2.HasMore);
        Assert.Equal(m1.PublicId, sortedPage2.Items.First().PublicId);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync("/api/v1/admin/merchants?sortBy=SqlInjection")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync("/api/v1/admin/merchants?cursor=invalid-cursor")).StatusCode);

        // 6. Per-merchant server-side payment summary endpoint
        var emptySummary = await adminClient.GetFromJsonAsync<AdminMerchantPaymentSummaryDto>(
            $"/api/v1/admin/merchants/{m1.PublicId}/payments/summary");
        Assert.NotNull(emptySummary);
        Assert.Equal(0, emptySummary!.TotalPayments);
        Assert.Null(emptySummary.PaymentSuccessRate);

        var credResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{m1.PublicId}/credentials",
            new CreateApiCredentialRequest("Summary Key", [
                GatewayScopes.PaymentsRead,
                GatewayScopes.PaymentsWrite,
                GatewayScopes.RefundsWrite
            ]));
        credResp.EnsureSuccessStatusCode();
        var m1Key = (await credResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        using var merchantClient = _factory.CreateClient();
        merchantClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", m1Key);

        // Merchant API key cannot access admin summary endpoint
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await merchantClient.GetAsync($"/api/v1/admin/merchants/{m1.PublicId}/payments/summary")).StatusCode);

        using (var payReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments"))
        {
            payReq.Headers.Add("Idempotency-Key", "mrc-sum-pay-1");
            payReq.Content = JsonContent.Create(new CreatePaymentRequest(
                4000,
                "USD",
                "MRC-SUM-1",
                "Captured Order",
                CaptureImmediately: true));
            var payResp = await merchantClient.SendAsync(payReq);
            Assert.True(payResp.IsSuccessStatusCode);
            var payment = (await payResp.Content.ReadFromJsonAsync<PaymentDto>())!;

            using var refReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{payment.PublicId}/refunds");
            refReq.Headers.Add("Idempotency-Key", "mrc-sum-ref-1");
            refReq.Content = JsonContent.Create(new CreateRefundRequest(1000, "Partial test"));
            var refResp = await merchantClient.SendAsync(refReq);
            Assert.True(refResp.IsSuccessStatusCode);
        }

        var populatedSummary = await adminClient.GetFromJsonAsync<AdminMerchantPaymentSummaryDto>(
            $"/api/v1/admin/merchants/{m1.PublicId}/payments/summary");
        Assert.NotNull(populatedSummary);
        Assert.Equal(1, populatedSummary!.TotalPayments);
        Assert.Equal(1, populatedSummary.SuccessfulPayments);
        Assert.Equal(100.0m, populatedSummary.PaymentSuccessRate);
        Assert.Equal(1, populatedSummary.TotalRefunds);
        Assert.NotNull(populatedSummary.LastPaymentAtUtc);

        var usdVolume = Assert.Single(populatedSummary.VolumeByCurrency);
        Assert.Equal("USD", usdVolume.Currency);
        Assert.Equal(4000, usdVolume.CapturedMinorUnits);
        Assert.Equal(1000, usdVolume.RefundedMinorUnits);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await adminClient.GetAsync("/api/v1/admin/merchants/mrc_doesnotexist/payments/summary")).StatusCode);
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }
}

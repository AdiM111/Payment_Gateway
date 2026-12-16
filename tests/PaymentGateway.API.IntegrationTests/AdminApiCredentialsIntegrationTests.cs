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

public sealed class AdminApiCredentialsIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase78-key-123456";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase78Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;

    private string _merchantAPublicId = string.Empty;
    private string _merchantBPublicId = string.Empty;
    private string _testCredAId = string.Empty;
    private string _liveCredBId = string.Empty;
    private string _testKeyA = string.Empty;
    private string _liveKeyB = string.Empty;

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
            "Phase78 Alpha Commerce",
            ["USD"],
            "mock"));
        mAResp.EnsureSuccessStatusCode();
        _merchantAPublicId = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!.PublicId;

        var mBResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase78 Beta Retail",
            ["USD"],
            "mock"));
        mBResp.EnsureSuccessStatusCode();
        _merchantBPublicId = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!.PublicId;

        var keyAResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantAPublicId}/credentials",
            new CreateApiCredentialRequest(
                "Alpha Test Key",
                [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite],
                Environment: "Test"));
        keyAResp.EnsureSuccessStatusCode();
        var createdA = (await keyAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;
        _testCredAId = createdA.Credential.PublicId;
        _testKeyA = createdA.PlaintextApiKey;

        var keyBResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantBPublicId}/credentials",
            new CreateApiCredentialRequest(
                "Beta Live Key",
                [GatewayScopes.PaymentsRead],
                Environment: "Live"));
        keyBResp.EnsureSuccessStatusCode();
        var createdB = (await keyBResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;
        _liveCredBId = createdB.Credential.PublicId;
        _liveKeyB = createdB.PlaintextApiKey;
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AdminApiCredentials_Endpoints_ShouldEnforceAdminAuthAndMerchantIsolation()
    {
        using var unauthClient = _factory.CreateClient();
        var unauthList = await unauthClient.GetAsync("/api/v1/admin/api-credentials");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthList.StatusCode);

        // Merchant API keys must never authorize cross-merchant Admin credential endpoints
        using var merchantClient = CreateMerchantClient(_testKeyA);
        var merchantAdminAttempt = await merchantClient.GetAsync("/api/v1/admin/api-credentials");
        Assert.Equal(HttpStatusCode.Unauthorized, merchantAdminAttempt.StatusCode);

        // Merchant's own credential listing is strictly scoped to its tenant
        var ownCredsResp = await merchantClient.GetAsync("/api/v1/merchant/credentials");
        ownCredsResp.EnsureSuccessStatusCode();
        var ownCreds = (await ownCredsResp.Content.ReadFromJsonAsync<ApiCredentialDto[]>())!;
        Assert.NotEmpty(ownCreds);
        Assert.All(ownCreds, c => Assert.Equal(_merchantAPublicId, c.MerchantPublicId));
        Assert.DoesNotContain(ownCreds, c => c.PublicId == _liveCredBId);

        // Cross-merchant tenant inspection must be denied with 403
        var crossMerchantResp = await merchantClient.GetAsync($"/api/v1/merchant/tenants/{_merchantBPublicId}");
        Assert.Equal(HttpStatusCode.Forbidden, crossMerchantResp.StatusCode);
    }

    [Fact]
    public async Task AdminApiCredentials_ListingDetailsFilteringPaginationAndSecretProtection_ShouldWorkEndToEnd()
    {
        Assert.StartsWith("pg_test_", _testKeyA, StringComparison.Ordinal);
        Assert.StartsWith("pg_live_", _liveKeyB, StringComparison.Ordinal);

        using var admin = CreateAdminClient();

        // Cross-merchant pagination
        var page1Resp = await admin.GetAsync("/api/v1/admin/api-credentials?pageSize=1");
        page1Resp.EnsureSuccessStatusCode();
        var page1 = (await page1Resp.Content.ReadFromJsonAsync<PagedResult<AdminApiCredentialSummaryDto>>())!;
        Assert.Single(page1.Items);
        Assert.True(page1.HasMore);
        Assert.False(string.IsNullOrWhiteSpace(page1.NextCursor));

        var page2Resp = await admin.GetAsync($"/api/v1/admin/api-credentials?pageSize=1&cursor={Uri.EscapeDataString(page1.NextCursor!)}");
        page2Resp.EnsureSuccessStatusCode();
        var page2 = (await page2Resp.Content.ReadFromJsonAsync<PagedResult<AdminApiCredentialSummaryDto>>())!;
        Assert.Single(page2.Items);
        Assert.NotEqual(page1.Items.First().PublicId, page2.Items.First().PublicId);

        // Filter by Environment = Live
        var liveOnlyResp = await admin.GetAsync("/api/v1/admin/api-credentials?environment=Live");
        liveOnlyResp.EnsureSuccessStatusCode();
        var liveOnly = (await liveOnlyResp.Content.ReadFromJsonAsync<PagedResult<AdminApiCredentialSummaryDto>>())!;
        Assert.Single(liveOnly.Items);
        Assert.Equal(_liveCredBId, liveOnly.Items.First().PublicId);
        Assert.Equal("Live", liveOnly.Items.First().Environment);

        // Invalid filter validation returns 400
        var invalidFilterResp = await admin.GetAsync("/api/v1/admin/api-credentials?environment=Staging");
        Assert.Equal(HttpStatusCode.BadRequest, invalidFilterResp.StatusCode);

        // Details + zero secret/hash leakage in raw JSON payload
        var detailsResp = await admin.GetAsync($"/api/v1/admin/api-credentials/{_liveCredBId}");
        detailsResp.EnsureSuccessStatusCode();
        var rawJson = await detailsResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(_liveKeyB.Split('.')[1], rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain("pbkdf2", rawJson, StringComparison.OrdinalIgnoreCase);

        var details = (await detailsResp.Content.ReadFromJsonAsync<AdminApiCredentialDetailsDto>())!;
        Assert.Equal(_liveCredBId, details.PublicId);
        Assert.Equal("Beta Live Key", details.Name);
        Assert.Equal("Live", details.Environment);
        Assert.Equal("Active", details.Status);
        Assert.NotEmpty(details.AuditEvents);
        Assert.Contains(details.AuditEvents, e => e.Action == "credential.created" && e.Outcome == "success");

        // Verify stored DB hash does not equal plaintext secret
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var stored = await db.ApiCredentials.AsNoTracking().FirstAsync(c => c.PublicId == _liveCredBId);
        Assert.DoesNotContain(_liveKeyB.Split('.')[1], stored.KeyHash, StringComparison.Ordinal);
        Assert.StartsWith("v1$pbkdf2-sha512$", stored.KeyHash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminApiCredentials_RevokeAndRotate_ShouldImmediatelyInvalidateOldKeysAndAudit()
    {
        using var admin = CreateAdminClient();

        // Create disposable key for rotation test preserving Live mode
        var createResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantAPublicId}/credentials",
            new CreateApiCredentialRequest(
                "Disposable Key",
                [GatewayScopes.PaymentsRead],
                Environment: "Live"));
        createResp.EnsureSuccessStatusCode();
        var created = (await createResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;

        using (var initialMerchantClient = CreateMerchantClient(created.PlaintextApiKey))
        {
            var meResp = await initialMerchantClient.GetAsync("/api/v1/merchant/me");
            Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);
        }

        // Rotate via /api/v1/admin/api-credentials/{id}/rotate
        var rotateResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/api-credentials/{created.Credential.PublicId}/rotate",
            new RotateApiCredentialRequest("Disposable Key v2"));
        rotateResp.EnsureSuccessStatusCode();
        var rotated = (await rotateResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!;
        Assert.NotEqual(created.Credential.PublicId, rotated.Credential.PublicId);
        Assert.StartsWith("pg_live_", rotated.PlaintextApiKey, StringComparison.Ordinal);

        // Old rotated key immediately returns 401
        using (var oldKeyClient = CreateMerchantClient(created.PlaintextApiKey))
        {
            var oldAttempt = await oldKeyClient.GetAsync("/api/v1/merchant/me");
            Assert.Equal(HttpStatusCode.Unauthorized, oldAttempt.StatusCode);
        }

        // New rotated key succeeds
        using (var newKeyClient = CreateMerchantClient(rotated.PlaintextApiKey))
        {
            var newAttempt = await newKeyClient.GetAsync("/api/v1/merchant/me");
            Assert.Equal(HttpStatusCode.OK, newAttempt.StatusCode);
        }

        // Revoke via /api/v1/admin/api-credentials/{id}/revoke
        var revokeResp = await admin.PostAsync(
            $"/api/v1/admin/api-credentials/{rotated.Credential.PublicId}/revoke",
            null);
        revokeResp.EnsureSuccessStatusCode();
        var revoked = (await revokeResp.Content.ReadFromJsonAsync<ApiCredentialDto>())!;
        Assert.False(revoked.IsActive);
        Assert.NotNull(revoked.RevokedAtUtc);

        // Revoked key immediately stops authenticating
        using (var revokedClient = CreateMerchantClient(rotated.PlaintextApiKey))
        {
            var revokedAttempt = await revokedClient.GetAsync("/api/v1/merchant/me");
            Assert.Equal(HttpStatusCode.Unauthorized, revokedAttempt.StatusCode);
        }

        // Verify filter by status = Revoked includes the revoked credential and audit log recorded revocation
        var revokedListResp = await admin.GetAsync($"/api/v1/admin/api-credentials?merchantId={_merchantAPublicId}&status=Revoked");
        revokedListResp.EnsureSuccessStatusCode();
        var revokedList = (await revokedListResp.Content.ReadFromJsonAsync<PagedResult<AdminApiCredentialSummaryDto>>())!;
        Assert.Contains(revokedList.Items, i => i.PublicId == rotated.Credential.PublicId && i.Status == "Revoked");

        var rotatedDetailsResp = await admin.GetAsync($"/api/v1/admin/api-credentials/{rotated.Credential.PublicId}");
        rotatedDetailsResp.EnsureSuccessStatusCode();
        var rotatedDetails = (await rotatedDetailsResp.Content.ReadFromJsonAsync<AdminApiCredentialDetailsDto>())!;
        Assert.Contains(rotatedDetails.AuditEvents, e => e.Action == "credential.rotated");
        Assert.Contains(rotatedDetails.AuditEvents, e => e.Action == "credential.revoked");
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private HttpClient CreateMerchantClient(string plaintextKey)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", plaintextKey);
        return client;
    }
}

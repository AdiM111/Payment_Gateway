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
        Assert.True(paths.TryGetProperty("/api/v1/merchant/me", out _));
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }
}

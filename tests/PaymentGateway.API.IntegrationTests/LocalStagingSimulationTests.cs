using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.API.IntegrationTests;

/// <summary>
/// Validates isolated Local Staging runtime behavior: separate database, Staging environment rules,
/// disabled Development seeder, disabled Swagger, HTTP cookie simulation flag, manual SuperAdmin bootstrap,
/// and strict fail-closed ProductionConfigValidator enforcement.
/// </summary>
public sealed class LocalStagingSimulationTests : IAsyncLifetime
{
    private readonly string _databaseName = $"PaymentGatewayDb_LocalStagingSim_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        _connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        var aesKeyWebhook = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var aesKeyMfa = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var bootstrapKey = "local-staging-sim-bootstrap-key-12345";
        var bootstrapKeyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(bootstrapKey)));

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Staging");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Payments"] = _connectionString,
                        ["Jwt:SigningKey"] = "local-staging-sim-jwt-key-minimum-32-bytes-long-entropy",
                        ["Jwt:Issuer"] = "PaymentGateway.API",
                        ["Jwt:Audience"] = "PaymentGateway.AdminConsole",
                        ["Security:MerchantCredentialPepper"] = "local-staging-sim-pepper",
                        ["Security:WebhookSecretEncryptionKey"] = aesKeyWebhook,
                        ["Security:MfaEncryptionKey"] = aesKeyMfa,
                        ["Cors:AllowedOrigins:0"] = "http://localhost:3001",
                        ["AuthCookies:ForceSecureCookies"] = "false",
                        ["Email:Provider"] = "DevelopmentLog",
                        ["Email:SenderEmail"] = "security@staging.localhost",
                        ["Email:PublicBaseUrl"] = "http://localhost:3001",
                        ["Mfa:EnforceStrictAccess"] = "true",
                        ["Swagger:Enabled"] = "false",
                        ["AdminAuth:Enabled"] = "true",
                        ["AdminAuth:AllowStaticProvisioningKey"] = "true",
                        ["AdminAuth:RequireMfaInProduction"] = "false",
                        ["AdminAuth:ProvisioningKeyHash"] = bootstrapKeyHash,
                        ["DevSeedAdmin:Enabled"] = "false"
                    });
                });

                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<PaymentGatewayDbContext>>();
                    services.AddDbContext<PaymentGatewayDbContext>(options =>
                        options.UseSqlServer(_connectionString, sql =>
                            sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName)));
                });
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.EnsureDeletedAsync();
            await _factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task LocalStagingHost_ShouldEnforceStagingIsolation_ManualBootstrap_AndHttpCookieSimulation()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false
        });

        // 1. Verify /health/ready and Staging /api/v1/system/info behavior (hides runtime details anonymously)
        var readyResp = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);

        var infoResp = await client.GetAsync("/api/v1/system/info");
        Assert.Equal(HttpStatusCode.OK, infoResp.StatusCode);
        var infoJson = await infoResp.Content.ReadAsStringAsync();
        Assert.Contains("\"Staging\"", infoJson, StringComparison.Ordinal);

        // 2. Verify Swagger is disabled in Staging
        var swaggerResp = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.NotFound, swaggerResp.StatusCode);

        // 3. Verify no default AdminUsers were auto-seeded in Staging
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            Assert.Empty(await db.AdminUsers.AsNoTracking().ToListAsync());
        }

        // 4. Manual SuperAdmin bootstrap via X-Admin-Key works in Staging without hardcoded passwords
        var bootstrapRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/users/bootstrap");
        bootstrapRequest.Headers.Add("X-Admin-Key", "local-staging-sim-bootstrap-key-12345");
        bootstrapRequest.Content = JsonContent.Create(new CreateAdminUserRequest(
            "Staging Operator",
            "staging.op@gateway.test",
            "Staging_Op_Password!2026",
            "SuperAdmin",
            MustChangePassword: false));
        var bootstrapResp = await client.SendAsync(bootstrapRequest);
        Assert.Equal(HttpStatusCode.Created, bootstrapResp.StatusCode);

        // 5. Sign in cleanly over local HTTP simulation and verify cookies do NOT force Secure when ForceSecureCookies=false
        var loginResp = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("staging.op@gateway.test", "Staging_Op_Password!2026"));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        Assert.True(loginResp.Headers.TryGetValues("Set-Cookie", out var setCookies));
        var cookieList = setCookies.ToList();
        Assert.Contains(cookieList, c => c.StartsWith("pg_refresh_token=", StringComparison.Ordinal) && !c.Contains("; secure", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(cookieList, c => c.StartsWith("pg_csrf_token=", StringComparison.Ordinal) && !c.Contains("; secure", StringComparison.OrdinalIgnoreCase));

        var loginPayload = (await loginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.True(loginPayload.MfaEnrollmentRequired);
        Assert.False(string.IsNullOrWhiteSpace(loginPayload.AccessToken));

        // 6. Strict MFA gate blocks admin endpoints until SuperAdmin completes TOTP enrollment
        using var setupClient = _factory.CreateClient();
        setupClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginPayload.AccessToken);
        var adminBlockedResp = await setupClient.GetAsync("/api/v1/admin/merchants");
        Assert.Equal(HttpStatusCode.Forbidden, adminBlockedResp.StatusCode);
    }
}

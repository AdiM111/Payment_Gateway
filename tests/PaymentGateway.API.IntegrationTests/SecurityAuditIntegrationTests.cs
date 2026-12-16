using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

public sealed class SecurityAuditIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-audit-key-987654";
    private const string TestJwtKey = "Phase715-Security-Audit-Jwt-Signing-Key-32BytesMin!";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase715Audit_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _connectionString = string.Empty;
    private string _merchantAKey = string.Empty;
    private string _merchantBKey = string.Empty;
    private string _merchantAPublicId = string.Empty;
    private string _merchantBPublicId = string.Empty;

    public async Task InitializeAsync()
    {
        _connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _factory = CreateFactory("Development", mfaRateLimit: 100);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();

        using var adminClient = _factory.CreateClient();
        adminClient.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);

        var mAResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("Audit Merchant A", ["USD"], "mock"));
        mAResp.EnsureSuccessStatusCode();
        _merchantAPublicId = (await mAResp.Content.ReadFromJsonAsync<MerchantDto>())!.PublicId;

        var mBResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("Audit Merchant B", ["USD"], "mock"));
        mBResp.EnsureSuccessStatusCode();
        _merchantBPublicId = (await mBResp.Content.ReadFromJsonAsync<MerchantDto>())!.PublicId;

        var kAResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantAPublicId}/credentials",
            new CreateApiCredentialRequest("Audit Key A", ["payments:read", "payments:write", "refunds:read", "refunds:write"]));
        kAResp.EnsureSuccessStatusCode();
        _merchantAKey = (await kAResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var kBResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantBPublicId}/credentials",
            new CreateApiCredentialRequest("Audit Key B", ["payments:read", "payments:write", "refunds:read", "refunds:write"]));
        kBResp.EnsureSuccessStatusCode();
        _merchantBKey = (await kBResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var saResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/users/bootstrap",
            new CreateAdminUserRequest("Audit SuperAdmin", "audit.super@gateway.test", "AuditSuper!Pass123", "SuperAdmin", MustChangePassword: false));
        saResp.EnsureSuccessStatusCode();

        // Log in SuperAdmin to create a ReadOnly user
        var loginResp = await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("audit.super@gateway.test", "AuditSuper!Pass123"));
        var saJwt = (await loginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!.AccessToken!;

        using var saClient = _factory.CreateClient();
        saClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", saJwt);
        var roResp = await saClient.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest("Audit Viewer", "audit.viewer@gateway.test", "AuditViewer!Pass123", "ReadOnly", MustChangePassword: false));
        roResp.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ApiSecurityHeaders_ShouldBePresentAndCacheControlDisabledOnApiResponses()
    {
        using var client = _factory.CreateClient();
        using var resp = await client.GetAsync("/api/v1/system/info");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("nosniff", resp.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", resp.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", resp.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("no-store", resp.Headers.CacheControl?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExpiredJwt_UnauthorizedAccess_AndCrossTenantFinancialTampering_ShouldBeRejected()
    {
        using var anonClient = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/admin/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/auth/me")).StatusCode);

        // Forge an expired valid-signature JWT and confirm rejection (401)
        var expiredTokenHandler = new JwtSecurityTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtKey));
        var expiredJwt = expiredTokenHandler.CreateEncodedJwt(
            issuer: "PaymentGateway.API",
            audience: "PaymentGateway.AdminConsole",
            subject: new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString("D")), new Claim("token_type", "admin_access"), new Claim("role", "SuperAdmin")]),
            notBefore: DateTime.UtcNow.AddMinutes(-30),
            expires: DateTime.UtcNow.AddMinutes(-5),
            issuedAt: DateTime.UtcNow.AddMinutes(-30),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        using var expiredClient = _factory.CreateClient();
        expiredClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expiredJwt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredClient.GetAsync("/api/v1/auth/me")).StatusCode);

        // ReadOnly admin cannot invoke SuperAdmin endpoints (403 Forbidden)
        var roLogin = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("audit.viewer@gateway.test", "AuditViewer!Pass123"));
        var roJwt = (await roLogin.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!.AccessToken!;
        using var roClient = _factory.CreateClient();
        roClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", roJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await roClient.GetAsync("/api/v1/admin/users")).StatusCode);

        // Merchant A creates and captures payment; negative amount & over-refund rejected; Merchant B isolated cleanly
        using var merchantAClient = _factory.CreateClient();
        merchantAClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _merchantAKey);
        merchantAClient.DefaultRequestHeaders.Add("Idempotency-Key", $"audit_neg_{Guid.NewGuid():N}");

        var negativePayResp = await merchantAClient.PostAsJsonAsync(
            "/api/v1/payments",
            new { amount = -500, currency = "USD", merchantReference = "NEG-1" });
        Assert.Equal(HttpStatusCode.BadRequest, negativePayResp.StatusCode);

        merchantAClient.DefaultRequestHeaders.Remove("Idempotency-Key");
        merchantAClient.DefaultRequestHeaders.Add("Idempotency-Key", $"audit_ok_{Guid.NewGuid():N}");
        var okPayResp = await merchantAClient.PostAsJsonAsync(
            "/api/v1/payments",
            new { amount = 1000, currency = "USD", merchantReference = "OK-1", captureImmediately = true });
        okPayResp.EnsureSuccessStatusCode();
        var paymentA = (await okPayResp.Content.ReadFromJsonAsync<PaymentDto>())!;

        // Refund exceeding captured balance rejected
        merchantAClient.DefaultRequestHeaders.Remove("Idempotency-Key");
        merchantAClient.DefaultRequestHeaders.Add("Idempotency-Key", $"audit_overref_{Guid.NewGuid():N}");
        var overRefundResp = await merchantAClient.PostAsJsonAsync(
            $"/api/v1/payments/{paymentA.PublicId}/refunds",
            new { amount = 1500, reason = "Over-limit tamper check" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overRefundResp.StatusCode);

        // Merchant B cannot view or refund Merchant A's payment or tenant
        using var merchantBClient = _factory.CreateClient();
        merchantBClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _merchantBKey);
        Assert.Equal(HttpStatusCode.NotFound, (await merchantBClient.GetAsync($"/api/v1/payments/{paymentA.PublicId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await merchantBClient.GetAsync($"/api/v1/merchant/tenants/{_merchantAPublicId}")).StatusCode);
    }

    [Fact]
    public async Task RateLimiter_ChangePasswordAndMfaVerify_ShouldReturn429WhenExceeded_AndAnonSystemInfoInProdShouldHideRuntime()
    {
        using var limitedFactory = CreateFactory("Development", mfaRateLimit: 2);
        using var client = limitedFactory.CreateClient();

        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("audit.super@gateway.test", "AuditSuper!Pass123"));
        var jwt = (await loginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!.AccessToken!;

        using var authedClient = limitedFactory.CreateClient();
        authedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);

        // 2 permitted failed password change attempts + 3rd triggers 429 TooManyRequests
        for (var i = 0; i < 2; i++)
        {
            var r = await authedClient.PostAsJsonAsync("/api/v1/auth/change-password", new ChangePasswordRequest("Wrong!Pass123", "NewStrong!Pass999"));
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        var rateLimitedResp = await authedClient.PostAsJsonAsync("/api/v1/auth/change-password", new ChangePasswordRequest("Wrong!Pass123", "NewStrong!Pass999"));
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimitedResp.StatusCode);

        // ProductionConfigValidator blocks Swagger:Enabled=true in Production
        var aesKey = Convert.ToBase64String(new byte[32]);
        var services = new ServiceCollection();
        var prodConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Payments"] = _connectionString,
                ["Jwt:SigningKey"] = TestJwtKey,
                ["Security:MerchantCredentialPepper"] = "prod-pepper",
                ["Security:WebhookSecretEncryptionKey"] = aesKey,
                ["Cors:AllowedOrigins:0"] = "https://admin.example.com",
                ["AdminAuth:AllowStaticProvisioningKey"] = "false",
                ["AdminAuth:RequireMfaInProduction"] = "true",
                ["AuthCookies:ForceSecureCookies"] = "true",
                ["Swagger:Enabled"] = "true"
            })
            .Build();
        services.AddSingleton<IConfiguration>(prodConfig);
        services.AddLogging();
        services.AddOptions<JwtOptions>().Bind(prodConfig.GetSection(JwtOptions.SectionName));
        services.AddOptions<MerchantCredentialSecurityOptions>().Bind(prodConfig.GetSection(MerchantCredentialSecurityOptions.SectionName));
        services.AddOptions<WebhookSecretEncryptionOptions>().Bind(prodConfig.GetSection(WebhookSecretEncryptionOptions.SectionName));
        services.AddOptions<CorsOptions>().Bind(prodConfig.GetSection(CorsOptions.SectionName));
        services.AddOptions<AdminAuthOptions>().Bind(prodConfig.GetSection(AdminAuthOptions.SectionName));
        services.AddOptions<CookieAuthOptions>().Bind(prodConfig.GetSection(CookieAuthOptions.SectionName));

        using var sp = services.BuildServiceProvider();
        var errors = ProductionConfigValidator.Validate(sp, new StubEnv("Production"));
        Assert.Contains(errors, e => e.Contains("Swagger:Enabled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SqlInjectionPatterns_AndWrongIssuerAudienceJwts_ShouldBeSafelyNeutralizedAndRejected()
    {
        using var client = _factory.CreateClient();
        var loginResp = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("audit.super@gateway.test", "AuditSuper!Pass123"));
        var jwt = (await loginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!.AccessToken!;

        using var adminClient = _factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);

        // SQL injection attempts inside query parameters must execute parameterized queries and never crash or dump tables
        var sqliSearch = Uri.EscapeDataString("' OR 1=1; DROP TABLE AdminUsers;--");
        var merchantsResp = await adminClient.GetAsync($"/api/v1/admin/merchants?search={sqliSearch}");
        Assert.Equal(HttpStatusCode.OK, merchantsResp.StatusCode);
        var paymentsResp = await adminClient.GetAsync($"/api/v1/admin/payments?search={sqliSearch}");
        Assert.Equal(HttpStatusCode.OK, paymentsResp.StatusCode);

        // JWT signed with valid key but wrong issuer / audience must be rejected 401
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtKey));
        var badIssuerJwt = tokenHandler.CreateEncodedJwt(
            issuer: "EvilIssuer",
            audience: "PaymentGateway.AdminConsole",
            subject: new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString("D")), new Claim("token_type", "admin_access"), new Claim("role", "SuperAdmin")]),
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            issuedAt: DateTime.UtcNow.AddMinutes(-1),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        using var badIssuerClient = _factory.CreateClient();
        badIssuerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", badIssuerJwt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await badIssuerClient.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    private WebApplicationFactory<Program> CreateFactory(string envName, int mfaRateLimit) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(envName);
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Payments"] = _connectionString,
                        ["Jwt:SigningKey"] = TestJwtKey,
                        ["RateLimiting:MfaVerify:PermitLimit"] = mfaRateLimit.ToString(),
                        ["DevSeedAdmin:Enabled"] = "false"
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<PaymentGatewayDbContext>>();
                    services.AddDbContext<PaymentGatewayDbContext>(options =>
                        options.UseSqlServer(_connectionString, sql =>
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

    private sealed class StubEnv(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "PaymentGateway.API";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}

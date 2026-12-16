using System.Collections.Concurrent;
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
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;

namespace PaymentGateway.API.IntegrationTests;

public sealed class AdminAuthIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase710-key-123456";
    private const string TestJwtSigningKey = "test-jwt-signing-key-with-at-least-64-bytes-entropy-0123456789abcd";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase710Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private readonly CapturingPasswordResetDispatcher _resetDispatcher = new();

    private string _merchantApiKey = string.Empty;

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

                    services.RemoveAll<IPasswordResetDispatcher>();
                    services.AddSingleton<IPasswordResetDispatcher>(_resetDispatcher);

                    services.PostConfigure<AdminAuthOptions>(options =>
                    {
                        options.Enabled = true;
                        options.AllowStaticProvisioningKey = true;
                        options.RequireMfaInProduction = true;
                        options.ProvisioningKey = TestAdminKey;
                    });

                    services.PostConfigure<JwtOptions>(options =>
                    {
                        options.Issuer = "PaymentGateway.API";
                        options.Audience = "PaymentGateway.AdminConsole";
                        options.SigningKey = TestJwtSigningKey;
                        options.AccessTokenLifetimeMinutes = 15;
                        options.RefreshTokenLifetimeDays = 7;
                    });

                    services.PostConfigure<PasswordHashingOptions>(options =>
                    {
                        // Faster iterations for integration test speed while preserving full PBKDF2-SHA512 format
                        options.Iterations = 100_000;
                    });

                    services.PostConfigure<LockoutOptions>(options =>
                    {
                        options.MaxFailedAttempts = 3;
                        options.LockoutMinutes = 15;
                    });
                    services.PostConfigure<DevelopmentAdminSeedOptions>(options => options.Enabled = false);
                });
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();

        // Provision a Merchant + API key to verify Merchant API key compatibility
        using var provisioningClient = CreateProvisioningClient();
        var mResp = await provisioningClient.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase710 Compatibility Merchant",
            ["USD"],
            "mock"));
        mResp.EnsureSuccessStatusCode();
        var merchant = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var kResp = await provisioningClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchant.PublicId}/credentials",
            new CreateApiCredentialRequest("Compat Key", [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite]));
        kResp.EnsureSuccessStatusCode();
        _merchantApiKey = (await kResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        // Bootstrap initial SuperAdmin account securely
        var bootstrapResp = await provisioningClient.PostAsJsonAsync(
            "/api/v1/admin/users/bootstrap",
            new CreateAdminUserRequest(
                "Root SuperAdmin",
                "superadmin@gateway.test",
                "RootSuper!Pass123",
                "SuperAdmin",
                MustChangePassword: false));
        Assert.Equal(HttpStatusCode.Created, bootstrapResp.StatusCode);
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AdminProvisioning_SecondBootstrapShouldFailAndNeverLeakHashes()
    {
        using var provisioningClient = CreateProvisioningClient();

        // Second bootstrap blocked once an active SuperAdmin exists
        var secondBootstrap = await provisioningClient.PostAsJsonAsync(
            "/api/v1/admin/users/bootstrap",
            new CreateAdminUserRequest(
                "Rogue SuperAdmin",
                "rogue@gateway.test",
                "RogueSuper!Pass123",
                "SuperAdmin"));
        Assert.Equal(HttpStatusCode.Forbidden, secondBootstrap.StatusCode);

        // Merchant API key cannot invoke admin auth or provisioning
        using var merchantClient = CreateMerchantClient(_merchantApiKey);
        var merchantBootstrap = await merchantClient.PostAsJsonAsync(
            "/api/v1/admin/users/bootstrap",
            new CreateAdminUserRequest("X", "x@test.local", "StrongPass!1234", "SuperAdmin"));
        Assert.Equal(HttpStatusCode.Unauthorized, merchantBootstrap.StatusCode);

        var merchantMe = await merchantClient.GetAsync("/api/v1/merchant/me");
        Assert.Equal(HttpStatusCode.OK, merchantMe.StatusCode);
    }

    [Fact]
    public async Task LoginRefreshReuseDetectionLogoutAndRbac_ShouldWorkEndToEnd()
    {
        using var cookieClient = CreateCookieClient();

        // Invalid login returns generic 401
        var badLogin = await cookieClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@gateway.test", "WrongPass!9999"));
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);

        // Valid login sets HttpOnly refresh cookie + CSRF cookie and returns JWT (no refreshToken/passwordHash in body)
        var loginResp = await cookieClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@gateway.test", "RootSuper!Pass123"));
        loginResp.EnsureSuccessStatusCode();
        var loginJson = await loginResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PasswordHash", loginJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PasswordSalt", loginJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pbkdf2", loginJson, StringComparison.OrdinalIgnoreCase);

        var setCookieHeaders = loginResp.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(setCookieHeaders, h => h.Contains("pg_refresh_token=", StringComparison.Ordinal) && h.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(setCookieHeaders, h => h.Contains("pg_csrf_token=", StringComparison.Ordinal));

        var session1 = (await loginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.Equal("SuperAdmin", session1.User.Role);
        Assert.NotNull(session1.AccessToken);
        Assert.NotEmpty(session1.AccessToken);

        // /api/v1/auth/me works with JWT
        cookieClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session1.AccessToken);
        var meResp = await cookieClient.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

        // Forged JWT rejected 401
        using var forgedClient = _factory.CreateClient();
        forgedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            session1.AccessToken[..^4] + "ABCD");
        Assert.Equal(HttpStatusCode.Unauthorized, (await forgedClient.GetAsync("/api/v1/auth/me")).StatusCode);

        // Admin JWT must NOT authorize merchant endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await cookieClient.GetAsync("/api/v1/merchant/me")).StatusCode);

        // Refresh without X-CSRF-Token when cookie present -> 403 Forbidden
        var noCsrfRefresh = await cookieClient.PostAsJsonAsync("/api/v1/auth/refresh", new { });
        Assert.Equal(HttpStatusCode.Forbidden, noCsrfRefresh.StatusCode);

        // Capture old cookie value before rotation to simulate replay later
        var oldRefreshCookie = ExtractCookieValue(setCookieHeaders, "pg_refresh_token");
        Assert.False(string.IsNullOrWhiteSpace(oldRefreshCookie));

        // Valid CSRF + HttpOnly refresh cookie rotates token cleanly
        using var refreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new { })
        };
        refreshReq.Headers.Add("X-CSRF-Token", session1.CsrfToken);
        var refreshResp = await cookieClient.SendAsync(refreshReq);
        refreshResp.EnsureSuccessStatusCode();
        var session2 = (await refreshResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.NotEqual(session1.AccessToken, session2.AccessToken);

        // Replay of old consumed refresh token triggers Reuse Detection & revokes entire family
        using var replayClient = _factory.CreateClient();
        replayClient.DefaultRequestHeaders.Add("Cookie", $"pg_refresh_token={oldRefreshCookie}; pg_csrf_token=csrf_test");
        replayClient.DefaultRequestHeaders.Add("X-CSRF-Token", "csrf_test");
        var replayResp = await replayClient.PostAsJsonAsync("/api/v1/auth/refresh", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, replayResp.StatusCode);

        // Even the newer session2 refresh cookie is now invalidated because family was revoked!
        using var postReuseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new { })
        };
        postReuseReq.Headers.Add("X-CSRF-Token", session2.CsrfToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await cookieClient.SendAsync(postReuseReq)).StatusCode);

        // RBAC Verification: SuperAdmin creates ReadOnly & Support users
        var roCreate = await cookieClient.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest("Viewer User", "readonly@gateway.test", "ReadOnly!Pass123", "ReadOnly", false));
        Assert.Equal(HttpStatusCode.Created, roCreate.StatusCode);

        var supportCreate = await cookieClient.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest("Support User", "support@gateway.test", "Support!Pass123", "Support", false));
        Assert.Equal(HttpStatusCode.Created, supportCreate.StatusCode);

        // Log in as ReadOnly
        using var roClient = CreateCookieClient();
        var roLogin = (await (await roClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("readonly@gateway.test", "ReadOnly!Pass123"))).Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        roClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", roLogin.AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await roClient.GetAsync("/api/v1/admin/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await roClient.GetAsync("/api/v1/admin/audit-logs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await roClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest("Blocked Merchant", ["USD"], "mock"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await roClient.GetAsync("/api/v1/admin/users")).StatusCode);

        // Logout revokes active ReadOnly session
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { })
        };
        logoutReq.Headers.Add("X-CSRF-Token", roLogin.CsrfToken);
        Assert.Equal(HttpStatusCode.OK, (await roClient.SendAsync(logoutReq)).StatusCode);

        using var afterLogoutRefresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new { })
        };
        afterLogoutRefresh.Headers.Add("X-CSRF-Token", roLogin.CsrfToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await roClient.SendAsync(afterLogoutRefresh)).StatusCode);
    }

    [Fact]
    public async Task ChangePasswordForgotResetLockoutAndInactiveUser_ShouldEnforceSecurityPolicies()
    {
        // SuperAdmin creates an Admin user for password & lockout flows
        using var superClient = _factory.CreateClient();
        var superLogin = (await (await superClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@gateway.test", "RootSuper!Pass123"))).Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        superClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", superLogin.AccessToken);

        var createAdminResp = await superClient.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest("Ops Admin", "ops@gateway.test", "InitialOps!Pass123", "Admin", true));
        Assert.Equal(HttpStatusCode.Created, createAdminResp.StatusCode);
        var opsUser = (await createAdminResp.Content.ReadFromJsonAsync<AdminUserSummaryDto>())!;

        // Login as Ops Admin and change password
        using var opsClient = _factory.CreateClient();
        var opsLogin = (await (await opsClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops@gateway.test", "InitialOps!Pass123"))).Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.True(opsLogin.User.MustChangePassword);
        opsClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opsLogin.AccessToken);

        var changeResp = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/change-password",
            new ChangePasswordRequest("InitialOps!Pass123", "UpdatedOps!Pass456"));
        Assert.Equal(HttpStatusCode.OK, changeResp.StatusCode);

        // Forgot -> Reset Password end-to-end
        var forgotResp = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/forgot-password",
            new ForgotPasswordRequest("ops@gateway.test"));
        Assert.Equal(HttpStatusCode.OK, forgotResp.StatusCode);
        Assert.True(_resetDispatcher.TokensByEmail.TryGetValue("ops@gateway.test", out var issuedResetToken));

        var resetResp = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/reset-password",
            new ResetPasswordRequest(issuedResetToken!, "ResetOps!Pass789"));
        Assert.Equal(HttpStatusCode.OK, resetResp.StatusCode);

        // Token is single-use
        var replayResetResp = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/reset-password",
            new ResetPasswordRequest(issuedResetToken!, "AnotherOps!Pass999"));
        Assert.Equal(HttpStatusCode.Unauthorized, replayResetResp.StatusCode);

        // Lockout after 3 invalid attempts
        for (var i = 0; i < 3; i++)
        {
            var bad = await opsClient.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest("ops@gateway.test", $"WrongPass!{i}999"));
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }

        var evenWithRightPassWhileLocked = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops@gateway.test", "ResetOps!Pass789"));
        Assert.Equal(HttpStatusCode.Unauthorized, evenWithRightPassWhileLocked.StatusCode);

        // Deactivate user immediately rejects login and active JWT
        var deactivateResp = await superClient.PostAsync($"/api/v1/admin/users/{opsUser.Id}/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivateResp.StatusCode);

        // Existing JWT issued earlier to opsUser now rejected because IsActive is checked on token validation
        Assert.Equal(HttpStatusCode.Unauthorized, (await opsClient.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    private HttpClient CreateProvisioningClient()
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

    private HttpClient CreateCookieClient()
    {
        return _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        });
    }

    private static string ExtractCookieValue(IEnumerable<string> setCookieHeaders, string cookieName)
    {
        foreach (var header in setCookieHeaders)
        {
            var prefix = $"{cookieName}=";
            if (header.StartsWith(prefix, StringComparison.Ordinal))
            {
                var semi = header.IndexOf(';', StringComparison.Ordinal);
                return semi > 0 ? header[prefix.Length..semi] : header[prefix.Length..];
            }
        }

        return string.Empty;
    }

    private sealed class CapturingPasswordResetDispatcher : IPasswordResetDispatcher
    {
        public ConcurrentDictionary<string, string> TokensByEmail { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task DispatchResetTokenAsync(
            string email,
            string fullName,
            string resetToken,
            DateTimeOffset expiresAtUtc,
            CancellationToken cancellationToken = default)
        {
            TokensByEmail[email] = resetToken;
            return Task.CompletedTask;
        }
    }
}

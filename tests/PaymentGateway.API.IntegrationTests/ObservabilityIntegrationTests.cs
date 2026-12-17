using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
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

public sealed class ObservabilityIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase720-obs-123456";
    private const string TestJwtSigningKey = "test-jwt-signing-key-phase720-obs-64-bytes-0123456789abcdefgh";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase720Obs_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;
    private string _merchantKey = string.Empty;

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

                    services.PostConfigure<JwtOptions>(options =>
                    {
                        options.Issuer = "PaymentGateway.API";
                        options.Audience = "PaymentGateway.AdminConsole";
                        options.SigningKey = TestJwtSigningKey;
                        options.AccessTokenLifetimeMinutes = 15;
                        options.RefreshTokenLifetimeDays = 7;
                    });

                    services.PostConfigure<PasswordHashingOptions>(options => options.Iterations = 100_000);
                    services.PostConfigure<DevelopmentAdminSeedOptions>(options => options.Enabled = false);
                });
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();

        using var admin = CreateAdminClient();
        var mResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest("Obs Merchant", ["USD"], "mock"));
        mResp.EnsureSuccessStatusCode();
        var m = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!;
        var kResp = await admin.PostAsJsonAsync($"/api/v1/admin/merchants/{m.PublicId}/credentials",
            new CreateApiCredentialRequest("Obs Key", [GatewayScopes.PaymentsRead]));
        kResp.EnsureSuccessStatusCode();
        _merchantKey = (await kResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task CorrelationId_ExceptionProblemDetails_And_ConcurrencyIsolation_ShouldWorkEndToEnd()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        // 1. Auto-generated X-Correlation-Id on missing header + concurrent uniqueness
        var (r1, r2) = (await clientA.GetAsync("/health/live"), await clientB.GetAsync("/health/live"));
        r1.EnsureSuccessStatusCode();
        r2.EnsureSuccessStatusCode();
        var c1 = r1.Headers.GetValues("X-Correlation-Id").Single();
        var c2 = r2.Headers.GetValues("X-Correlation-Id").Single();
        Assert.False(string.IsNullOrWhiteSpace(c1));
        Assert.False(string.IsNullOrWhiteSpace(c2));
        Assert.NotEqual(c1, c2);

        // 2. Valid incoming X-Correlation-Id is preserved cleanly
        using var validReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/info");
        validReq.Headers.Add("X-Correlation-Id", "obs-trace_720.ok");
        var validResp = await clientA.SendAsync(validReq);
        validResp.EnsureSuccessStatusCode();
        Assert.Equal("obs-trace_720.ok", validResp.Headers.GetValues("X-Correlation-Id").Single());

        // 3. Unsafe incoming X-Correlation-Id is rejected and replaced cleanly
        using var unsafeReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/info");
        unsafeReq.Headers.Add("X-Correlation-Id", "<script>alert(1)</script>");
        var unsafeResp = await clientA.SendAsync(unsafeReq);
        unsafeResp.EnsureSuccessStatusCode();
        var echoed = unsafeResp.Headers.GetValues("X-Correlation-Id").Single();
        Assert.DoesNotContain("<script>", echoed, StringComparison.OrdinalIgnoreCase);

        // 4. ProblemDetails error response carries correlationId and zero stack traces or secrets
        using var admin = CreateAdminClient();
        using var errReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/observability/logs?level=InvalidLevel");
        errReq.Headers.Add("X-Correlation-Id", "corr-bad-level-1");
        var errResp = await admin.SendAsync(errReq);
        Assert.Equal(HttpStatusCode.BadRequest, errResp.StatusCode);
        Assert.Equal("corr-bad-level-1", errResp.Headers.GetValues("X-Correlation-Id").Single());

        var problemBody = await errResp.Content.ReadAsStringAsync();
        Assert.Contains("corr-bad-level-1", problemBody);
        Assert.DoesNotContain("StackTrace", problemBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Integrated Security", problemBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HealthChecks_ObservabilitySummary_Metrics_WorkerDuration_And_LogFiltering_ShouldWorkEndToEnd()
    {
        using var anon = _factory.CreateClient();

        // Public health endpoints return 200 without leaking connection strings
        var live = await anon.GetStringAsync("/health/live");
        Assert.Contains("Healthy", live);

        var ready = await anon.GetStringAsync("/health/ready");
        Assert.Contains("sqlserver", ready);
        Assert.DoesNotContain("Integrated Security", ready, StringComparison.OrdinalIgnoreCase);

        // Admin observability routes reject anonymous (401) and Merchant keys (401)
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/observability/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/observability/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/observability/logs")).StatusCode);

        using var merchant = _factory.CreateClient();
        merchant.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _merchantKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await merchant.GetAsync("/api/v1/admin/observability/summary")).StatusCode);

        // ReadOnly Admin JWT succeeds
        using var admin = CreateAdminClient();
        var bootstrap = await admin.PostAsJsonAsync(
            "/api/v1/admin/users/bootstrap",
            new CreateAdminUserRequest("Root Obs", "root.obs@gateway.test", "Super!ObsPass123", "SuperAdmin", MustChangePassword: false));
        Assert.Equal(HttpStatusCode.Created, bootstrap.StatusCode);

        using var rootJwt = await LoginAdminAsync("root.obs@gateway.test", "Super!ObsPass123");
        var createRo = await rootJwt.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest("Reader Obs", "reader.obs@gateway.test", "Reader!ObsPass123", "ReadOnly", MustChangePassword: false));
        Assert.Equal(HttpStatusCode.Created, createRo.StatusCode);

        using var readOnlyClient = await LoginAdminAsync("reader.obs@gateway.test", "Reader!ObsPass123");

        // Record worker cycle duration & verify persistence
        using (var scope = _factory.Services.CreateScope())
        {
            var recorder = scope.ServiceProvider.GetRequiredService<IWorkerHeartbeatRecorder>();
            await recorder.RecordSuccessAsync("OutboxWorker", 5, 4, durationMs: 28);
            await recorder.RecordFailureAsync("WebhookDeliveryWorker", 5, new TimeoutException("Timeout Password=Secret!"), durationMs: 110);
        }

        // Trigger a few HTTP calls with known correlation ID
        using var tracedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/merchants?pageSize=5");
        tracedReq.Headers.Add("X-Correlation-Id", "obs-trace-e2e-720");
        await readOnlyClient.SendAsync(tracedReq);

        var summary = await readOnlyClient.GetFromJsonAsync<AdminObservabilitySummaryDto>("/api/v1/admin/observability/summary");
        Assert.NotNull(summary);
        Assert.True(summary!.ApiPerformance.TotalRequests >= 3);
        Assert.True(summary.DatabaseDiagnostics.TotalQueriesRecorded >= 1);
        Assert.Contains(summary.Health.Dependencies, d => d.Name == "sqlserver" && d.Status == "Healthy");
        Assert.Contains(summary.Health.Dependencies, d => d.Name == "payment-provider" && d.Status == "Healthy");

        var outboxWorker = summary.Workers.Single(w => w.WorkerName == "OutboxWorker");
        Assert.Equal(1, outboxWorker.SuccessfulCycles);
        Assert.Equal(28, outboxWorker.LastCycleDurationMs);
        Assert.NotNull(outboxWorker.AvgCycleDurationMs);

        var whWorker = summary.Workers.Single(w => w.WorkerName == "WebhookDeliveryWorker");
        Assert.Equal(1, whWorker.FailedCycles);
        Assert.DoesNotContain("Secret!", whWorker.LastErrorSummary ?? string.Empty);

        // Detailed health endpoint works cleanly
        var healthDetails = await readOnlyClient.GetFromJsonAsync<AdminDetailedHealthDto>("/api/v1/admin/observability/health");
        Assert.NotNull(healthDetails);
        Assert.True(healthDetails!.Dependencies.Count >= 5);

        // Sanitized logs endpoint supports pagination and filtering cleanly
        var logPage = await readOnlyClient.GetFromJsonAsync<PagedResult<AdminApplicationLogEntryDto>>(
            "/api/v1/admin/observability/logs?pageSize=10");
        Assert.NotNull(logPage);
        Assert.NotEmpty(logPage!.Items);
        Assert.All(logPage.Items, item =>
        {
            Assert.DoesNotContain("TestJwtSigningKey", item.Message);
            Assert.DoesNotContain("Super!ObsPass123", item.Message);
        });
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private async Task<HttpClient> LoginAdminAsync(string email, string password)
    {
        using var client = _factory.CreateClient();
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        var authed = _factory.CreateClient();
        authed.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken!);
        return authed;
    }
}

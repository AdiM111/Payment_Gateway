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
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;

namespace PaymentGateway.API.IntegrationTests;

public sealed class AdminDashboardIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase720-key-123456";
    private const string TestJwtSigningKey = "test-jwt-signing-key-phase720-at-least-64-bytes-entropy-0123456789";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase720Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;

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

                    services.PostConfigure<PasswordHashingOptions>(options =>
                    {
                        options.Iterations = 100_000;
                    });

                    services.PostConfigure<DevelopmentAdminSeedOptions>(options => options.Enabled = false);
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
    public async Task DashboardEndpoints_EmptyDatabase_ZeroPayments_Authorization_AndValidation_ShouldBehaveCorrectly()
    {
        // 1. Anonymous requests must return 401 Unauthorized
        using var anonClient = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/admin/dashboard/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/admin/dashboard/analytics")).StatusCode);

        using var adminClient = CreateProvisioningAdminClient();

        // 2. Empty database returns valid 200 OK with zero totals (never throws)
        var emptySummary = await adminClient.GetFromJsonAsync<AdminDashboardSummaryDto>("/api/v1/admin/dashboard/summary");
        Assert.NotNull(emptySummary);
        Assert.Equal(0, emptySummary!.TotalMerchants);
        Assert.Equal(0, emptySummary.ActiveMerchants);
        Assert.Equal(0, emptySummary.TotalPayments);
        Assert.Equal(0, emptySummary.SuccessfulPayments);
        Assert.Equal(0, emptySummary.FailedPayments);
        Assert.Equal(0, emptySummary.PendingPayments);
        Assert.Equal(0, emptySummary.TotalRefunds);
        Assert.Null(emptySummary.PaymentSuccessRate);
        Assert.Empty(emptySummary.VolumeByCurrency);
        Assert.Empty(emptySummary.RefundsByCurrency);

        var emptyAnalytics = await adminClient.GetFromJsonAsync<AdminDashboardAnalyticsDto>("/api/v1/admin/dashboard/analytics");
        Assert.NotNull(emptyAnalytics);
        Assert.Empty(emptyAnalytics!.AvailableCurrencies);
        Assert.Empty(emptyAnalytics.DailySeries);
        Assert.Empty(emptyAnalytics.DailyCurrencySeries);
        Assert.Empty(emptyAnalytics.StatusDistribution);

        // 3. Invalid UTC date range & currency return 400 Bad Request
        var invalidRangeResp = await adminClient.GetAsync(
            "/api/v1/admin/dashboard/summary?fromUtc=2026-12-15T00:00:00Z&toUtc=2026-12-10T00:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, invalidRangeResp.StatusCode);

        var invalidSpanResp = await adminClient.GetAsync(
            "/api/v1/admin/dashboard/analytics?fromUtc=2025-01-01T00:00:00Z&toUtc=2026-12-15T00:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, invalidSpanResp.StatusCode);

        var invalidCurrencyResp = await adminClient.GetAsync(
            "/api/v1/admin/dashboard/analytics?currency=XXX");
        Assert.Equal(HttpStatusCode.BadRequest, invalidCurrencyResp.StatusCode);

        // 4. Create 2 Active merchants + 1 Deactivated merchant + 0 payments -> counts merchants accurately
        var m1 = await CreateMerchantViaApiAsync(adminClient, "Dash Alpha", ["USD"]);
        var m2 = await CreateMerchantViaApiAsync(adminClient, "Dash Beta", ["INR"]);
        var m3 = await CreateMerchantViaApiAsync(adminClient, "Dash Inactive", ["USD"]);
        var deactivateResp = await adminClient.PostAsync($"/api/v1/admin/merchants/{m3.PublicId}/deactivate", null);
        deactivateResp.EnsureSuccessStatusCode();

        // Merchant API key must NOT access Admin dashboard endpoints
        var credResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{m1.PublicId}/credentials",
            new CreateApiCredentialRequest("Dash M1 Key", [GatewayScopes.PaymentsRead, GatewayScopes.RefundsRead]));
        credResp.EnsureSuccessStatusCode();
        var m1Key = (await credResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        using var merchantClient = CreateBearerClient(m1Key);
        var merchantSummaryResp = await merchantClient.GetAsync("/api/v1/admin/dashboard/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, merchantSummaryResp.StatusCode);

        var merchantAnalyticsResp = await merchantClient.GetAsync("/api/v1/admin/dashboard/analytics");
        Assert.Equal(HttpStatusCode.Unauthorized, merchantAnalyticsResp.StatusCode);

        // Platform with merchants but 0 payments returns real merchant counts and zero payment metrics
        var zeroPaySummary = await adminClient.GetFromJsonAsync<AdminDashboardSummaryDto>("/api/v1/admin/dashboard/summary");
        Assert.NotNull(zeroPaySummary);
        Assert.Equal(3, zeroPaySummary!.TotalMerchants);
        Assert.Equal(2, zeroPaySummary.ActiveMerchants);
        Assert.Equal(0, zeroPaySummary.TotalPayments);
        Assert.Equal(0, zeroPaySummary.TotalRefunds);

        // 5. ReadOnly admin role IS permitted to read Admin dashboard summary & analytics
        var bootstrapResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/users/bootstrap",
            new CreateAdminUserRequest("Root Super", "super.dash@gateway.test", "Super!DashPass123", "SuperAdmin", MustChangePassword: false));
        Assert.Equal(HttpStatusCode.Created, bootstrapResp.StatusCode);

        using var superJwtClient = await LoginAdminAsync("super.dash@gateway.test", "Super!DashPass123");
        var createReadOnlyResp = await superJwtClient.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest("Dash Reader", "reader.dash@gateway.test", "Reader!DashPass123", "ReadOnly", MustChangePassword: false));
        Assert.Equal(HttpStatusCode.Created, createReadOnlyResp.StatusCode);

        using var readOnlyClient = await LoginAdminAsync("reader.dash@gateway.test", "Reader!DashPass123");
        var readOnlySummary = await readOnlyClient.GetFromJsonAsync<AdminDashboardSummaryDto>("/api/v1/admin/dashboard/summary");
        Assert.NotNull(readOnlySummary);
        Assert.Equal(3, readOnlySummary!.TotalMerchants);
        Assert.Equal(2, readOnlySummary.ActiveMerchants);
    }

    [Fact]
    public async Task DashboardAggregation_Over100Payments_MultiMerchant_MultiCurrency_Refunds_AndDateBoundaries_ShouldAggregateAccuratelyInSql()
    {
        var nowUtc = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var from7dUtc = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        var to7dUtc = new DateTimeOffset(2026, 12, 16, 23, 59, 59, TimeSpan.Zero);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();

            var usd = Currency.FromCode("USD");
            var inr = Currency.FromCode("INR");
            var jpy = Currency.FromCode("JPY");

            var m1 = Merchant.Create("Alpha Cross-Border", [usd, inr], nowUtc.AddDays(-25), "mock");
            var m2 = Merchant.Create("Beta APAC", [usd, jpy], nowUtc.AddDays(-12), "mock");
            var m3 = Merchant.Create("Gamma Inactive", [usd], nowUtc.AddDays(-40), "mock");
            m3.Suspend(nowUtc.AddDays(-5));

            db.Merchants.AddRange(m1, m2, m3);

            // Seed 125+ cross-merchant records (>100 page size!) directly via Domain entities

            // 1) 110 Captured USD payments in 7d window (across M1 & M2, including exact inclusive from7dUtc and to7dUtc boundaries)
            for (var i = 0; i < 110; i++)
            {
                var created = i switch
                {
                    0 => from7dUtc, // exact lower inclusive boundary
                    1 => to7dUtc,   // exact upper inclusive boundary
                    _ => nowUtc.AddDays(-(i % 5))
                };
                var p = Payment.Create(
                    i % 2 == 0 ? m1.Id : m2.Id,
                    Money.Positive(1000, usd),
                    "mock",
                    created,
                    merchantReference: $"USD-CAP-{i}");
                var att = p.RecordAttempt(PaymentOperationType.Capture, $"pk-cap-{i}", created);
                att.MarkSucceeded($"mref-cap-{i}", created);
                p.Capture(1000, $"mref-cap-{i}", "succeeded", created);
                db.Payments.Add(p);
            }

            // 2) 2 Authorized USD payments in 7d (Successful count, 0 CapturedMinorUnits -> not double counted as captured)
            for (var i = 0; i < 2; i++)
            {
                var p = Payment.Create(m1.Id, Money.Positive(2500, usd), "mock", nowUtc.AddDays(-1), $"USD-AUTH-{i}");
                var att = p.RecordAttempt(PaymentOperationType.Authorize, $"pk-auth-{i}", nowUtc.AddDays(-1));
                att.MarkSucceeded($"mref-auth-{i}", nowUtc.AddDays(-1));
                p.Authorize($"mref-auth-{i}", "authorized", nowUtc.AddDays(-1));
                db.Payments.Add(p);
            }

            // 3) 3 Failed USD payments in 7d
            for (var i = 0; i < 3; i++)
            {
                var p = Payment.Create(m2.Id, Money.Positive(5000, usd), "mock", nowUtc.AddDays(-2), $"USD-FAIL-{i}");
                var att = p.RecordAttempt(PaymentOperationType.Capture, $"pk-fail-{i}", nowUtc.AddDays(-2));
                att.MarkFailed("card_declined", "Insufficient funds", nowUtc.AddDays(-2));
                p.Fail("card_declined", "Insufficient funds", null, "failed", nowUtc.AddDays(-2));
                db.Payments.Add(p);
            }

            // 4) 2 Pending payments (1 RequiresAction, 1 Processing) in 7d
            var reqAction = Payment.Create(m1.Id, Money.Positive(3000, usd), "mock", nowUtc.AddDays(-3), "USD-ACT-1");
            reqAction.MarkRequiresAction("mref-act-1", "requires_action", nowUtc.AddDays(-3), "https://mock.test/3ds");
            db.Payments.Add(reqAction);

            var processing = Payment.Create(m2.Id, Money.Positive(3000, usd), "mock", nowUtc.AddDays(-3), "USD-PROC-1");
            processing.MarkProcessing("mref-proc-1", "processing", nowUtc.AddDays(-3));
            db.Payments.Add(processing);

            // 5) 1 Cancelled USD payment in 7d
            var cancelled = Payment.Create(m1.Id, Money.Positive(4000, usd), "mock", nowUtc.AddDays(-4), "USD-CANC-1");
            cancelled.Cancel("cancelled", nowUtc.AddDays(-4));
            db.Payments.Add(cancelled);

            // 6) 3 Captured INR payments in 7d (50,000 paise each = 150,000)
            for (var i = 0; i < 3; i++)
            {
                var p = Payment.Create(m1.Id, Money.Positive(50000, inr), "mock", nowUtc.AddDays(-1), $"INR-CAP-{i}");
                p.Capture(50000, $"mref-inr-{i}", "succeeded", nowUtc.AddDays(-1));
                db.Payments.Add(p);
            }

            // 7) 1 PartiallyRefunded INR payment (100,000 captured) with:
            //    - 1 Succeeded partial refund (25,000)
            //    - 1 Failed refund (10,000) -> MUST NOT inflate SucceededMinorUnits
            //    - 1 Pending refund (15,000) -> counted in TotalRefunds & PendingMinorUnits, NOT SucceededMinorUnits
            var inrPartialPay = Payment.Create(m1.Id, Money.Positive(100000, inr), "mock", nowUtc.AddDays(-2), "INR-PARTIAL");
            inrPartialPay.Capture(100000, "mref-inr-part", "succeeded", nowUtc.AddDays(-2));
            var refInrSucceeded = inrPartialPay.CreateRefund(Money.Positive(25000, inr), "ref-inr-ok", nowUtc.AddDays(-1), "Customer partial");
            refInrSucceeded.MarkSucceeded("rref-inr-1", "succeeded", nowUtc.AddDays(-1));
            inrPartialPay.ApplySucceededRefund(refInrSucceeded, nowUtc.AddDays(-1));

            var refInrFailed = inrPartialPay.CreateRefund(Money.Positive(10000, inr), "ref-inr-fail", nowUtc.AddDays(-1), "Retry failed");
            refInrFailed.MarkFailed("provider_error", "Transient failure", null, "failed", nowUtc.AddDays(-1));

            var refInrPending = inrPartialPay.CreateRefund(Money.Positive(15000, inr), "ref-inr-pend", nowUtc.AddDays(-1), "Pending check");
            refInrPending.MarkPending("rref-inr-p1", "pending", nowUtc.AddDays(-1));
            db.Payments.Add(inrPartialPay);

            // 8) 1 Fully Refunded JPY zero-decimal payment (5000 JPY captured, 5000 JPY succeeded refund)
            var jpyPay = Payment.Create(m2.Id, Money.Positive(5000, jpy), "mock", nowUtc.AddDays(-1), "JPY-FULL");
            jpyPay.Capture(5000, "mref-jpy-1", "succeeded", nowUtc.AddDays(-1));
            var refJpySucceeded = jpyPay.CreateRefund(Money.Positive(5000, jpy), "ref-jpy-ok", nowUtc.AddDays(-1), "Full JPY refund");
            refJpySucceeded.MarkSucceeded("rref-jpy-1", "succeeded", nowUtc.AddDays(-1));
            jpyPay.ApplySucceededRefund(refJpySucceeded, nowUtc.AddDays(-1));
            db.Payments.Add(jpyPay);

            // 9) 2 older Captured USD payments (20 days ago) -> outside 7d, inside 30d
            for (var i = 0; i < 2; i++)
            {
                var older = nowUtc.AddDays(-20);
                var p = Payment.Create(m2.Id, Money.Positive(99000, usd), "mock", older, $"USD-OLD-{i}");
                p.Capture(99000, $"mref-old-{i}", "succeeded", older);
                db.Payments.Add(p);
            }

            await db.SaveChangesAsync();
        }

        using var admin = CreateProvisioningAdminClient();

        // Query 7-day window -> must include 123 payments (110 USD Cap + 2 USD Auth + 3 USD Fail + 2 Pend + 1 Canc + 3 INR Cap + 1 INR PartRef + 1 JPY Ref)
        var summary7d = await admin.GetFromJsonAsync<AdminDashboardSummaryDto>(
            $"/api/v1/admin/dashboard/summary?fromUtc={Uri.EscapeDataString(from7dUtc.ToString("O"))}&toUtc={Uri.EscapeDataString(to7dUtc.ToString("O"))}");

        Assert.NotNull(summary7d);
        Assert.Equal(3, summary7d!.TotalMerchants);
        Assert.Equal(2, summary7d.ActiveMerchants);
        Assert.Equal(123, summary7d.TotalPayments);
        Assert.Equal(117, summary7d.SuccessfulPayments);
        Assert.Equal(3, summary7d.FailedPayments);
        Assert.Equal(2, summary7d.PendingPayments);
        Assert.Equal(1, summary7d.CancelledPayments);
        Assert.Equal(Math.Round(117m * 100m / 123m, 1, MidpointRounding.AwayFromZero), summary7d.PaymentSuccessRate);

        // Refunds: 3 INR (1 Succeeded 25000, 1 Failed, 1 Pending 15000) + 1 JPY (Succeeded 5000) = 4 total
        Assert.Equal(4, summary7d.TotalRefunds);
        Assert.Equal(2, summary7d.SucceededRefunds);
        Assert.Equal(1, summary7d.PendingRefunds);
        Assert.Equal(1, summary7d.FailedRefunds);
        Assert.Equal(0, summary7d.CancelledRefunds);

        // Currencies MUST stay separated (USD, INR, JPY — never summed together)
        var usdVol = Assert.Single(summary7d.VolumeByCurrency, v => v.Currency == "USD");
        Assert.Equal(118, usdVol.PaymentCount);
        Assert.Equal(112, usdVol.SuccessfulPaymentCount);
        Assert.Equal(110_000L, usdVol.CapturedMinorUnits);
        Assert.Equal(0L, usdVol.RefundedMinorUnits);

        var inrVol = Assert.Single(summary7d.VolumeByCurrency, v => v.Currency == "INR");
        Assert.Equal(4, inrVol.PaymentCount);
        Assert.Equal(4, inrVol.SuccessfulPaymentCount);
        Assert.Equal(250_000L, inrVol.CapturedMinorUnits);
        Assert.Equal(25_000L, inrVol.RefundedMinorUnits);

        var jpyVol = Assert.Single(summary7d.VolumeByCurrency, v => v.Currency == "JPY");
        Assert.Equal(1, jpyVol.PaymentCount);
        Assert.Equal(5_000L, jpyVol.CapturedMinorUnits);
        Assert.Equal(5_000L, jpyVol.RefundedMinorUnits);

        // Query 30-day window -> picks up the 2 extra older USD payments (Total 125, USD Captured 110,000 + 198,000 = 308,000)
        var from30dUtc = nowUtc.AddDays(-30);
        var summary30d = await admin.GetFromJsonAsync<AdminDashboardSummaryDto>(
            $"/api/v1/admin/dashboard/summary?fromUtc={Uri.EscapeDataString(from30dUtc.ToString("O"))}&toUtc={Uri.EscapeDataString(to7dUtc.ToString("O"))}");

        Assert.NotNull(summary30d);
        Assert.Equal(125, summary30d!.TotalPayments);
        var usd30d = Assert.Single(summary30d.VolumeByCurrency, v => v.Currency == "USD");
        Assert.Equal(308_000L, usd30d.CapturedMinorUnits);

        // Analytics 7d endpoint + currency filter
        var analytics7d = await admin.GetFromJsonAsync<AdminDashboardAnalyticsDto>(
            $"/api/v1/admin/dashboard/analytics?fromUtc={Uri.EscapeDataString(from7dUtc.ToString("O"))}&toUtc={Uri.EscapeDataString(to7dUtc.ToString("O"))}");

        Assert.NotNull(analytics7d);
        Assert.Equal(["INR", "JPY", "USD"], analytics7d!.AvailableCurrencies);
        Assert.Equal(123, analytics7d.StatusDistribution.Sum(x => x.Count));
        Assert.Equal(123, analytics7d.DailySeries.Sum(x => x.TotalPayments));
        Assert.Equal(4, analytics7d.DailySeries.Sum(x => x.RefundCount));
        Assert.True(analytics7d.DailySeries.Sum(x => x.AttemptCount) >= 115);

        // Explicit currency filter (?currency=USD) scopes series strictly to USD without changing AvailableCurrencies
        var analyticsUsd = await admin.GetFromJsonAsync<AdminDashboardAnalyticsDto>(
            $"/api/v1/admin/dashboard/analytics?fromUtc={Uri.EscapeDataString(from7dUtc.ToString("O"))}&toUtc={Uri.EscapeDataString(to7dUtc.ToString("O"))}&currency=usd");

        Assert.NotNull(analyticsUsd);
        Assert.Equal("USD", analyticsUsd!.SelectedCurrency);
        Assert.Equal(118, analyticsUsd.StatusDistribution.Sum(x => x.Count));
        Assert.Equal(110_000L, analyticsUsd.DailySeries.Sum(x => x.CapturedMinorUnits));
        Assert.All(analyticsUsd.DailyCurrencySeries, row => Assert.Equal("USD", row.Currency));

        // Direct SQL verification: verify EF Core translates GroupBy queries cleanly without throwing
        using (var verifyScope = _factory.Services.CreateScope())
        {
            var svc = verifyScope.ServiceProvider.GetRequiredService<IAdminDashboardService>();
            var directSummary = await svc.GetSummaryAsync(new AdminDashboardQuery(from7dUtc, to7dUtc));
            Assert.Equal(123, directSummary.TotalPayments);
        }
    }

    private HttpClient CreateProvisioningAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private HttpClient CreateBearerClient(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<HttpClient> LoginAdminAsync(string email, string password)
    {
        using var client = _factory.CreateClient();
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        return CreateBearerClient(auth.AccessToken!);
    }

    private static async Task<MerchantDto> CreateMerchantViaApiAsync(
        HttpClient adminClient,
        string name,
        IReadOnlyCollection<string> currencies)
    {
        var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            name,
            currencies,
            "mock"));
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>())!;
    }
}

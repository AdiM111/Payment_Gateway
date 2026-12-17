using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Providers;

namespace PaymentGateway.API.IntegrationTests;

/// <summary>
/// Enterprise Compliance, Financial Controls, and Multi-Currency / Sandbox Payment Certification suite
/// covering ISO 4217 currency precision (0/2/3 decimals), raw PAN/CVV rejection, ledger invariant
/// verification, and Razorpay Sandbox tamper/live-mode certification guards.
/// </summary>
public sealed class PaymentCertificationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-cert-key-987654321";
    private const string TestRazorpayKeyId = "rzp_test_certKey123";
    private const string TestRazorpayKeySecret = "rzp_test_certSecret_xyz_999";
    private const string TestRazorpayWebhookSecret = "rzp_whsec_cert_secret_888";

    private readonly string _databaseName = $"PaymentGatewayDb_Cert_{Guid.NewGuid():N}";
    private readonly CertificationRazorpayStubHandler _razorpayStub = new();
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
                        options.RequireMfaInProduction = false;
                        options.ProvisioningKey = TestAdminKey;
                    });

                    services.PostConfigure<RazorpayOptions>(options =>
                    {
                        options.Enabled = true;
                        options.Mode = "Sandbox";
                        options.BaseUrl = "https://api.razorpay.com/v1/";
                        options.KeyId = TestRazorpayKeyId;
                        options.KeySecret = TestRazorpayKeySecret;
                        options.WebhookSecret = TestRazorpayWebhookSecret;
                        options.TimeoutSeconds = 10;
                        options.MaxSafeGetRetries = 1;
                    });

                    services.AddHttpClient(RazorpayPaymentProvider.HttpClientName)
                        .ConfigurePrimaryHttpMessageHandler(() => _razorpayStub);
                });
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        SqlConnection.ClearAllPools();

        try
        {
            await using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
            await conn.OpenAsync();
            var escaped = _databaseName.Replace("]", "]]", StringComparison.Ordinal);
            var literal = _databaseName.Replace("'", "''", StringComparison.Ordinal);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"IF DB_ID(N'{literal}') IS NOT NULL BEGIN ALTER DATABASE [{escaped}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{escaped}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
        }
    }

    [Fact]
    public async Task Compliance_RawCardholderDataInPaymentAndRefundMetadata_ShouldBeRejectedWith400()
    {
        var (merchantClient, _) = await ProvisionMerchantAsync("Compliance Card Guard", ["USD"], "mock");

        foreach (var forbiddenKey in new[] { "pan", "card_number", "cvv", "expiry", "trackdata" })
        {
            using var payReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
            {
                Content = JsonContent.Create(new CreatePaymentRequest(
                    1500,
                    "USD",
                    MerchantReference: $"COMP-{forbiddenKey}-{Guid.NewGuid():N}"[..24],
                    Metadata: new Dictionary<string, string> { [forbiddenKey] = "4111111111111111" }))
            };
            payReq.Headers.Add("Idempotency-Key", $"comp-pay-{forbiddenKey}");
            var payResp = await merchantClient.SendAsync(payReq);
            Assert.Equal(HttpStatusCode.BadRequest, payResp.StatusCode);
        }

        // Create valid captured payment and confirm refund metadata also rejects raw card keys
        using var okPayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(2000, "USD", CaptureImmediately: true))
        };
        okPayReq.Headers.Add("Idempotency-Key", "comp-valid-pay");
        var okPayResp = await merchantClient.SendAsync(okPayReq);
        okPayResp.EnsureSuccessStatusCode();
        var payment = (await okPayResp.Content.ReadFromJsonAsync<PaymentDto>())!;

        using var badRefReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{payment.PublicId}/refunds")
        {
            Content = JsonContent.Create(new CreateRefundRequest(
                500,
                "Customer dispute",
                Metadata: new Dictionary<string, string> { ["cvv"] = "999" }))
        };
        badRefReq.Headers.Add("Idempotency-Key", "comp-bad-ref");
        var badRefResp = await merchantClient.SendAsync(badRefReq);
        Assert.Equal(HttpStatusCode.BadRequest, badRefResp.StatusCode);
    }

    [Fact]
    public async Task Certification_MultiCurrencyExponentsAndFinancialIntegrityReport_ShouldReconcileToExactMinorUnits()
    {
        var (merchantClient, _) = await ProvisionMerchantAsync("ISO4217 Cert Corp", ["JPY", "USD", "KWD"], "mock");

        // 0-decimal JPY: 1200 yen
        var jpyPay = await CreateCapturedPaymentAsync(merchantClient, 1200, "JPY", "cert-jpy-1");
        Assert.Equal("JPY", jpyPay.Currency);
        await CreateRefundAsync(merchantClient, jpyPay.PublicId, 450, "cert-jpy-ref-1");

        // 2-decimal USD: $50.00 (5000 cents)
        var usdPay = await CreateCapturedPaymentAsync(merchantClient, 5000, "USD", "cert-usd-1");
        Assert.Equal("USD", usdPay.Currency);
        await CreateRefundAsync(merchantClient, usdPay.PublicId, 1250, "cert-usd-ref-1");

        // 3-decimal KWD: 15.750 KWD (15750 fils)
        var kwdPay = await CreateCapturedPaymentAsync(merchantClient, 15750, "KWD", "cert-kwd-1");
        Assert.Equal("KWD", kwdPay.Currency);
        await CreateRefundAsync(merchantClient, kwdPay.PublicId, 5750, "cert-kwd-ref-1");

        // Auth enforcement on financial integrity endpoint
        using var anon = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/financial-controls/integrity")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await merchantClient.GetAsync("/api/v1/admin/financial-controls/integrity")).StatusCode);

        using var admin = CreateAdminClient();
        var integrity = await admin.GetFromJsonAsync<FinancialIntegrityReportDto>("/api/v1/admin/financial-controls/integrity");
        Assert.NotNull(integrity);
        Assert.True(integrity!.IsBalanced);
        Assert.Equal(3, integrity.TotalPaymentsChecked);
        Assert.Equal(3, integrity.TotalRefundsChecked);
        Assert.Equal(0, integrity.AmountBoundViolationCount);
        Assert.Equal(0, integrity.RefundLedgerMismatchCount);
        Assert.Equal(0, integrity.StatusBalanceViolationCount);

        var jpyLedger = integrity.Currencies.Single(c => c.Currency == "JPY");
        Assert.Equal(0, jpyLedger.CurrencyExponent);
        Assert.Equal(1200, jpyLedger.GrossCapturedMinorUnits);
        Assert.Equal(450, jpyLedger.SucceededRefundedMinorUnits);
        Assert.Equal(750, jpyLedger.NetSettledMinorUnits);

        var usdLedger = integrity.Currencies.Single(c => c.Currency == "USD");
        Assert.Equal(2, usdLedger.CurrencyExponent);
        Assert.Equal(5000, usdLedger.GrossCapturedMinorUnits);
        Assert.Equal(1250, usdLedger.SucceededRefundedMinorUnits);
        Assert.Equal(3750, usdLedger.NetSettledMinorUnits);

        var kwdLedger = integrity.Currencies.Single(c => c.Currency == "KWD");
        Assert.Equal(3, kwdLedger.CurrencyExponent);
        Assert.Equal(15750, kwdLedger.GrossCapturedMinorUnits);
        Assert.Equal(5750, kwdLedger.SucceededRefundedMinorUnits);
        Assert.Equal(10000, kwdLedger.NetSettledMinorUnits);
    }

    [Fact]
    public async Task Certification_RazorpaySandboxTamperAndLiveGuard_ShouldRejectUnsafeOperations()
    {
        // Live mode must always fail validation in RazorpayConfigValidator
        var liveValidationErrors = RazorpayConfigValidator.Validate(
            new RazorpayOptions
            {
                Enabled = true,
                Mode = "Live",
                KeyId = "rzp_live_blocked",
                KeySecret = "secret",
                WebhookSecret = "whsec"
            },
            isDevOrTesting: false);
        Assert.NotEmpty(liveValidationErrors);

        var (rzpClient, _) = await ProvisionMerchantAsync("Razorpay Cert Tenant", ["INR"], "razorpay");

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(49900, "INR", MerchantReference: "CERT-RZP-1"))
        };
        createReq.Headers.Add("Idempotency-Key", "cert-rzp-create-1");
        var createResp = await rzpClient.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Accepted, createResp.StatusCode);
        var payment = (await createResp.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal("RequiresAction", payment.Status);
        Assert.NotNull(payment.Checkout);
        Assert.Equal(TestRazorpayKeyId, payment.Checkout!.PublishableKeyId);

        // Tampered Razorpay Checkout HMAC signature must be rejected cleanly
        using var verifyBadReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{payment.PublicId}/verify")
        {
            Content = JsonContent.Create(new VerifyPaymentRequest(
                payment.Checkout.OrderId,
                "pay_cert_1",
                "0000tampered_hmac_signature"))
        };
        verifyBadReq.Headers.Add("Idempotency-Key", "cert-rzp-bad-verify");
        var verifyBadResp = await rzpClient.SendAsync(verifyBadReq);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, verifyBadResp.StatusCode);

        // Tampered Razorpay webhook signature must be rejected with 401
        using var anon = _factory.CreateClient();
        using var badWhReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/razorpay")
        {
            Content = new StringContent("{\"event\":\"payment.captured\"}", Encoding.UTF8, "application/json")
        };
        badWhReq.Headers.Add("X-Razorpay-Signature", "invalid_sig");
        var badWhResp = await anon.SendAsync(badWhReq);
        Assert.Equal(HttpStatusCode.Unauthorized, badWhResp.StatusCode);

        // Valid Checkout verification transitions cleanly & ledger remains balanced
        var validSig = ComputeHmacSha256Hex(TestRazorpayKeySecret, $"{payment.Checkout.OrderId}|pay_cert_1");
        using var verifyOkReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{payment.PublicId}/verify")
        {
            Content = JsonContent.Create(new VerifyPaymentRequest(
                payment.Checkout.OrderId,
                "pay_cert_1",
                validSig))
        };
        verifyOkReq.Headers.Add("Idempotency-Key", "cert-rzp-ok-verify");
        var verifyOkResp = await rzpClient.SendAsync(verifyOkReq);
        Assert.Equal(HttpStatusCode.OK, verifyOkResp.StatusCode);

        using var admin = CreateAdminClient();
        var integrity = await admin.GetFromJsonAsync<FinancialIntegrityReportDto>("/api/v1/admin/financial-controls/integrity");
        Assert.NotNull(integrity);
        Assert.True(integrity!.IsBalanced);
    }

    private async Task<(HttpClient Client, string MerchantPublicId)> ProvisionMerchantAsync(
        string name,
        string[] currencies,
        string provider)
    {
        using var admin = CreateAdminClient();
        var mResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(name, currencies, provider));
        mResp.EnsureSuccessStatusCode();
        var merchant = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var kResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchant.PublicId}/credentials",
            new CreateApiCredentialRequest($"{name} Key", GatewayScopes.All.ToArray(), Environment: "Test"));
        kResp.EnsureSuccessStatusCode();
        var key = (await kResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return (client, merchant.PublicId);
    }

    private static async Task<PaymentDto> CreateCapturedPaymentAsync(
        HttpClient client,
        long minorUnits,
        string currency,
        string idemKey)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(
                minorUnits,
                currency,
                MerchantReference: $"REF-{idemKey}",
                CaptureImmediately: true))
        };
        req.Headers.Add("Idempotency-Key", idemKey);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<PaymentDto>())!;
    }

    private static async Task CreateRefundAsync(
        HttpClient client,
        string paymentPublicId,
        long minorUnits,
        string idemKey)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{paymentPublicId}/refunds")
        {
            Content = JsonContent.Create(new CreateRefundRequest(minorUnits, "Certification partial refund"))
        };
        req.Headers.Add("Idempotency-Key", idemKey);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private static string ComputeHmacSha256Hex(string secret, string payload)
    {
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexStringLower(digest);
    }

    private sealed class CertificationRazorpayStubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;

            if (request.Method == HttpMethod.Post && path.EndsWith("/v1/orders", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(new
                {
                    id = "order_cert_1",
                    entity = "order",
                    amount = 49900,
                    currency = "INR",
                    status = "created"
                }));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/v1/payments/pay_cert_1", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(new
                {
                    id = "pay_cert_1",
                    entity = "payment",
                    amount = 49900,
                    currency = "INR",
                    status = "captured",
                    order_id = "order_cert_1",
                    captured = true
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage JsonResponse(object payload) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
    }
}

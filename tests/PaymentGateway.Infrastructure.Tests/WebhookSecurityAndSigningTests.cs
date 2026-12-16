using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Webhooks;
using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class WebhookSecurityAndSigningTests
{
    [Theory]
    [InlineData("https://webhooks.merchant.example.com/events", true, true)]
    [InlineData("https://8.8.8.8/hook", true, true)]
    [InlineData("http://webhooks.merchant.example.com/events", true, false)]
    [InlineData("https://localhost/hook", true, false)]
    [InlineData("https://api.localhost/hook", true, false)]
    [InlineData("https://service.local/hook", true, false)]
    [InlineData("https://metadata.google.internal/computeMetadata/v1/", true, false)]
    [InlineData("https://user:pass@webhooks.merchant.example.com/hook", true, false)]
    [InlineData("https://webhooks.merchant.example.com:9000/hook", true, false)]
    [InlineData("https://127.0.0.1/hook", true, false)]
    [InlineData("https://10.0.0.5/hook", true, false)]
    [InlineData("https://172.16.10.1/hook", true, false)]
    [InlineData("https://192.168.1.50/hook", true, false)]
    [InlineData("https://169.254.169.254/latest/meta-data/", true, false)]
    [InlineData("https://100.64.0.1/hook", true, false)]
    [InlineData("https://[::1]/hook", true, false)]
    [InlineData("https://[fc00::1]/hook", true, false)]
    [InlineData("https://[fe80::1]/hook", true, false)]
    public void WebhookUrlValidator_ShouldEnforceHttpsAndSsrfRules(string url, bool requireHttps, bool expectedValid)
    {
        var validator = new WebhookUrlValidator();
        var valid = validator.TryValidateUrl(url, requireHttps, out _);

        Assert.Equal(expectedValid, valid);
    }

    [Fact]
    public async Task SsrfSafeHandler_ShouldBlockDnsResolvingToLoopbackAtConnectionTime()
    {
        var validator = new WebhookUrlValidator();
        using var handler = SsrfSafeWebhookHttpSender.CreateSsrfSafeHandler(validator, TimeSpan.FromSeconds(10));
        using var client = new HttpClient(handler);

        // "localhost" resolves to 127.0.0.1 / ::1 at ConnectCallback time (DNS rebinding protection)
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.PostAsync("https://localhost/hook", new StringContent("{}", Encoding.UTF8, "application/json")));

        Assert.Contains("SSRF defense blocked", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SsrfSafeWebhookHttpSender_ShouldRejectRedirectsWithoutFollowing()
    {
        var redirectHandler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Redirect);
            resp.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/");
            return resp;
        });

        var factory = new StubHttpClientFactory(new HttpClient(redirectHandler));
        var sender = new SsrfSafeWebhookHttpSender(
            factory,
            new WebhookUrlValidator(),
            new TestOptionsMonitor<WebhookDeliveryOptions>(new WebhookDeliveryOptions { RequireHttps = true }));

        var result = await sender.SendAsync(
            "https://webhooks.merchant.example.com/events",
            Encoding.UTF8.GetBytes("{}"),
            new WebhookSignatureHeaders("evt_1", 1700000000, "t=1700000000,v1=abc"));

        Assert.False(result.Succeeded);
        Assert.False(result.IsTransientFailure);
        Assert.Equal(302, result.StatusCode);
    }

    [Fact]
    public void WebhookSigner_ShouldSignExactBytesAndSupportRotatedSecrets()
    {
        var signer = new WebhookSigner();
        var body = Encoding.UTF8.GetBytes("{\"eventType\":\"payment.captured\"}");
        var eventId = "evt_123456";
        var ts = 1797250000L;

        var headers = signer.Sign(eventId, ts, body, ["whsec_new_secret", "whsec_old_secret"]);

        Assert.True(WebhookSigner.VerifySignature(eventId, ts, body, headers.SignatureHeader, "whsec_new_secret"));
        Assert.True(WebhookSigner.VerifySignature(eventId, ts, body, headers.SignatureHeader, "whsec_old_secret"));
        Assert.False(WebhookSigner.VerifySignature(eventId, ts, body, headers.SignatureHeader, "whsec_wrong_secret"));

        var tamperedBody = Encoding.UTF8.GetBytes("{\"eventType\":\"payment.failed\"}");
        Assert.False(WebhookSigner.VerifySignature(eventId, ts, tamperedBody, headers.SignatureHeader, "whsec_new_secret"));
    }

    [Fact]
    public void MockProviderWebhookHandler_ShouldVerifySignatureAndTimestampTolerance()
    {
        const string secret = "mock_webhook_test_secret_123456";
        var handler = new MockProviderWebhookHandler(
            new TestOptionsMonitor<MockWebhookOptions>(new MockWebhookOptions
            {
                WebhookSecret = secret,
                WebhookTimestampToleranceSeconds = 300
            }));

        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var body = Encoding.UTF8.GetBytes(
            """{"eventId":"evt_m_1","eventType":"payment.captured","providerReference":"mock_pay_1","capturedMinorUnits":2500}""");

        var validSig = MockProviderWebhookHandler.ComputeSignatureHex(secret, now.ToUnixTimeSeconds(), body);
        var validHeaders = new Dictionary<string, string>
        {
            [MockProviderWebhookHandler.SignatureHeaderName] = $"t={now.ToUnixTimeSeconds()},v1={validSig}"
        };

        var ok = handler.VerifyAndParse(body, validHeaders, now);
        Assert.True(ok.Succeeded);
        Assert.Equal(NormalizedWebhookEventType.PaymentCaptured, ok.Event!.NormalizedType);
        Assert.Equal(2500, ok.Event.CapturedMinorUnits);

        // Invalid signature
        var badHeaders = new Dictionary<string, string>
        {
            [MockProviderWebhookHandler.SignatureHeaderName] = $"t={now.ToUnixTimeSeconds()},v1=0000000000000000"
        };
        Assert.False(handler.VerifyAndParse(body, badHeaders, now).Succeeded);

        // Expired timestamp
        var expiredTs = now.AddMinutes(-10).ToUnixTimeSeconds();
        var expiredSig = MockProviderWebhookHandler.ComputeSignatureHex(secret, expiredTs, body);
        var expiredHeaders = new Dictionary<string, string>
        {
            [MockProviderWebhookHandler.SignatureHeaderName] = $"t={expiredTs},v1={expiredSig}"
        };
        Assert.False(handler.VerifyAndParse(body, expiredHeaders, now).Succeeded);
    }

    [Fact]
    public void SensitiveDataDestructuringPolicy_ShouldRedactWebhookSigningSecrets()
    {
        var policy = new SensitiveDataDestructuringPolicy();
        var factory = new SimplePropertyFactory();

        var endpointDto = new MerchantWebhookEndpointDto(
            "ep_1",
            "https://webhooks.merchant.example.com/hook",
            "Active",
            ["payment.captured"],
            0,
            DateTimeOffset.UtcNow,
            null,
            null);

        var created = new CreatedMerchantWebhookEndpointDto(endpointDto, "whsec_super_secret_should_redact");
        Assert.True(policy.TryDestructure(created, factory, out var value1));
        var s1 = Assert.IsType<StructureValue>(value1);
        var secretProp1 = s1.Properties.Single(p => p.Name == nameof(CreatedMerchantWebhookEndpointDto.SigningSecret));
        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, ((ScalarValue)secretProp1.Value).Value);

        var rotated = new RotatedWebhookSecretDto("ep_1", "whsec_new_secret_should_redact", DateTimeOffset.UtcNow);
        Assert.True(policy.TryDestructure(rotated, factory, out var value2));
        var s2 = Assert.IsType<StructureValue>(value2);
        var secretProp2 = s2.Properties.Single(p => p.Name == nameof(RotatedWebhookSecretDto.NewSigningSecret));
        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, ((ScalarValue)secretProp2.Value).Value);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class StubHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class SimplePropertyFactory : ILogEventPropertyValueFactory
    {
        public LogEventPropertyValue CreatePropertyValue(object? value, bool destructureObjects = false) =>
            new ScalarValue(value);
    }
}

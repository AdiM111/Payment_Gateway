using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Notifications;
using PaymentGateway.Infrastructure.Security;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class EmailAndTotpSecurityTests
{
    [Fact]
    public void Rfc6238TotpService_VerifyTotpAndReplayProtection_ShouldEnforceTimeWindowAndSingleUsePerStep()
    {
        var secret = Rfc6238TotpService.GenerateBase32Secret();
        Assert.True(secret.Length >= 32);

        var now = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        var currentCode = Rfc6238TotpService.ComputeTotpForTime(secret, now);
        var previousStepCode = Rfc6238TotpService.ComputeTotpForTime(secret, now.AddSeconds(-30));
        var staleCode = Rfc6238TotpService.ComputeTotpForTime(secret, now.AddSeconds(-180));

        Assert.Matches(@"^\d{6}$", currentCode);
        Assert.True(Rfc6238TotpService.VerifyTotp(secret, currentCode, now, allowedDriftSteps: 1, out var matchedStep));
        Assert.True(Rfc6238TotpService.VerifyTotp(secret, previousStepCode, now, allowedDriftSteps: 1, out var prevStep));
        Assert.Equal(matchedStep - 1, prevStep);
        Assert.False(Rfc6238TotpService.VerifyTotp(secret, staleCode, now, allowedDriftSteps: 1, out _));
        Assert.False(Rfc6238TotpService.VerifyTotp(secret, "00000A", now, allowedDriftSteps: 1, out _));

        // AdminUser entity enforces monotonically increasing time step to prevent same-window replay
        var user = AdminUser.Create("Security Admin", "sec@gateway.test", "hash", "salt", AdminRole.Admin, now, mustChangePassword: false);
        user.BeginMfaEnrollment("v1:cipher", now.AddMinutes(10), now);
        user.CompleteMfaEnrollment(matchedStep, now);

        Assert.False(user.TryRecordTotpTimeStep(matchedStep, now.AddSeconds(5)));
        Assert.False(user.TryRecordTotpTimeStep(matchedStep - 1, now.AddSeconds(5)));
        Assert.True(user.TryRecordTotpTimeStep(matchedStep + 1, now.AddSeconds(30)));
    }

    [Fact]
    public void Rfc6238TotpService_ProvisioningUriAndRecoveryCodes_ShouldBeFormattedCleanly()
    {
        var secret = Rfc6238TotpService.GenerateBase32Secret();
        var uri = Rfc6238TotpService.BuildProvisioningUri("PaymentGateway.Prod", "ops+admin@example.com", secret);

        Assert.StartsWith("otpauth://totp/", uri, StringComparison.Ordinal);
        Assert.Contains($"secret={secret}", uri, StringComparison.Ordinal);
        Assert.Contains("issuer=PaymentGateway.Prod", uri, StringComparison.Ordinal);
        Assert.Contains("digits=6", uri, StringComparison.Ordinal);

        var code = Rfc6238TotpService.GenerateRecoveryCode();
        Assert.Matches(@"^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
        Assert.Equal(code.Replace("-", "", StringComparison.Ordinal), Rfc6238TotpService.NormalizeRecoveryCode($"  {code.ToLowerInvariant()}  "));
    }

    [Fact]
    public void MfaSecretProtector_AesGcmRoundTrip_ShouldEncryptWithUniqueNonceAndRejectTampering()
    {
        var keyBytes = RandomNumberGenerator.GetBytes(32);
        var keyBase64 = Convert.ToBase64String(keyBytes);

        var protector = CreateSecretProtector("Production", keyBase64);
        var secret = Rfc6238TotpService.GenerateBase32Secret();

        var encrypted1 = protector.Protect(secret);
        var encrypted2 = protector.Protect(secret);

        Assert.StartsWith("v1:", encrypted1, StringComparison.Ordinal);
        Assert.NotEqual(secret, encrypted1);
        Assert.NotEqual(encrypted1, encrypted2);
        Assert.Equal(secret, protector.Unprotect(encrypted1));
        Assert.Equal(secret, protector.Unprotect(encrypted2));

        // Tamper ciphertext byte
        var tamperedBytes = Convert.FromBase64String(encrypted1[3..]);
        tamperedBytes[^1] ^= 0xFF;
        var tamperedPayload = $"v1:{Convert.ToBase64String(tamperedBytes)}";
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(tamperedPayload));

        // Production without configured key must fail closed
        var unconfiguredProd = CreateSecretProtector("Production", null);
        Assert.Throws<InvalidOperationException>(() => unconfiguredProd.Protect(secret));
    }

    [Fact]
    public void TransactionalEmailTemplateService_ShouldHtmlEncodeAndConstructSafeUrlsForAllTemplates()
    {
        var templateSvc = new TransactionalEmailTemplateService(new StaticOptionsMonitor<EmailOptions>(new EmailOptions
        {
            Provider = "SendGrid",
            SenderEmail = "security@gateway.example",
            SenderName = "Payment Gateway Security",
            PublicBaseUrl = "https://console.gateway.example/"
        }));

        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var xssName = "<script>alert('xss')</script>Admin";
        var reset = templateSvc.BuildPasswordResetEmail("admin@gateway.example", xssName, "tok+with/chars=1", now.AddMinutes(30));
        var verify = templateSvc.BuildEmailVerificationEmail("admin@gateway.example", xssName, "verify_tok_1", now.AddMinutes(30));
        var alert = templateSvc.BuildSecurityNotificationEmail("admin@gateway.example", xssName, "Password Changed", "Session revoked", now);
        var enroll = templateSvc.BuildMfaEnrollmentNotificationEmail("admin@gateway.example", xssName, now);
        var mfaChange = templateSvc.BuildMfaSecurityChangeEmail("admin@gateway.example", xssName, "Recovery codes regenerated", now);

        Assert.Equal("PasswordReset", reset.TemplateName);
        Assert.DoesNotContain("<script>", reset.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", reset.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("https://console.gateway.example/reset-password?token=tok%2Bwith%2Fchars%3D1", reset.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("https://console.gateway.example/reset-password?token=tok%2Bwith%2Fchars%3D1", reset.TextBody, StringComparison.Ordinal);

        Assert.Equal("EmailVerification", verify.TemplateName);
        Assert.Contains("https://console.gateway.example/verify-email?token=verify_tok_1", verify.HtmlBody, StringComparison.Ordinal);

        Assert.Equal("AdminSecurityNotification", alert.TemplateName);
        Assert.Equal("MfaEnrollment", enroll.TemplateName);
        Assert.Equal("MfaSecurityChange", mfaChange.TemplateName);
    }

    [Fact]
    public async Task SendGridEmailSender_ShouldHandleSuccessTransientAndPermanentFailuresSafely()
    {
        var opts = new EmailOptions
        {
            Provider = "SendGrid",
            SenderEmail = "security@gateway.example",
            SenderName = "Gateway Security",
            PublicBaseUrl = "https://console.gateway.example",
            TimeoutSeconds = 5,
            SendGrid = new SendGridEmailOptions
            {
                ApiKey = "SG.fake_test_token_1234567890",
                BaseUrl = "https://api.sendgrid.com/v3/"
            }
        };

        var capturedAuth = string.Empty;
        var stubSuccess = new StubSendGridHttpFactory(_ =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.Accepted);
            msg.Headers.Add("X-Message-Id", "sg_msg_001");
            return msg;
        }, req => capturedAuth = req.Headers.Authorization?.ToString() ?? string.Empty);

        var sender = new SendGridEmailSender(stubSuccess, new StaticOptionsMonitor<EmailOptions>(opts), NullLogger<SendGridEmailSender>.Instance);
        var message = new EmailMessage("ops@gateway.example", "Ops", "Test Subject", "<p>Hi</p>", "Hi", "AdminSecurityNotification");

        var ok = await sender.SendAsync(message);
        Assert.True(ok.Succeeded);
        Assert.Equal("sg_msg_001", ok.ProviderMessageId);
        Assert.Equal("Bearer SG.fake_test_token_1234567890", capturedAuth);

        var stubRateLimit = new StubSendGridHttpFactory(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var transient = await new SendGridEmailSender(stubRateLimit, new StaticOptionsMonitor<EmailOptions>(opts), NullLogger<SendGridEmailSender>.Instance).SendAsync(message);
        Assert.False(transient.Succeeded);
        Assert.True(transient.IsTransientFailure);

        var stubBadRequest = new StubSendGridHttpFactory(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var permanent = await new SendGridEmailSender(stubBadRequest, new StaticOptionsMonitor<EmailOptions>(opts), NullLogger<SendGridEmailSender>.Instance).SendAsync(message);
        Assert.False(permanent.Succeeded);
        Assert.False(permanent.IsTransientFailure);
    }

    [Fact]
    public void EmailAndMfaConfigValidators_AndSanitizers_ShouldEnforceSecurityDefaults()
    {
        var badEmailOpts = new EmailOptions
        {
            Provider = "SendGrid",
            SenderEmail = "",
            PublicBaseUrl = "http://insecure.local",
            PasswordResetTokenExpiryMinutes = 30,
            TimeoutSeconds = 15,
            SendGrid = new SendGridEmailOptions { ApiKey = "" }
        };

        var emailErrors = EmailConfigValidator.Validate(badEmailOpts, isDevOrTesting: false);
        Assert.Contains(emailErrors, e => e.Contains("SenderEmail", StringComparison.Ordinal));
        Assert.Contains(emailErrors, e => e.Contains("HTTPS", StringComparison.Ordinal));
        Assert.Contains(emailErrors, e => e.Contains("ApiKey", StringComparison.Ordinal));

        var mfaErrors = MfaConfigValidator.Validate(new MfaOptions(), "not-base64!", isDevOrTesting: false);
        Assert.Single(mfaErrors);

        var sanitized = DiagnosticSanitizer.SanitizeText("Failure sending with SG.abc123SecretToken_xyz987 and totp=654321 and recoveryCode=AAAA-BBBB-CCCC");
        Assert.NotNull(sanitized);
        Assert.DoesNotContain("abc123SecretToken", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("654321", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAA-BBBB-CCCC", sanitized, StringComparison.Ordinal);

        Assert.True(SensitiveDataDestructuringPolicy.IsSensitiveKey("encryptedMfaSecret"));
        Assert.True(SensitiveDataDestructuringPolicy.IsSensitiveKey("manualEntryKey"));
        Assert.True(SensitiveDataDestructuringPolicy.IsSensitiveKey("provisioningUri"));
        Assert.True(SensitiveDataDestructuringPolicy.IsSensitiveKey("recoveryCodes"));
        Assert.True(SensitiveDataDestructuringPolicy.IsSensitiveKey("mfaChallengeToken"));
    }

    [Fact]
    public void Rfc6238TotpService_OfficialAppendixBVector_AndIpv6SsrfRanges_ShouldVerify()
    {
        // RFC 6238 Appendix B HMAC-SHA1 seed "12345678901234567890" -> Base32 "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"
        const string rfcSeedBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        var t59 = DateTimeOffset.FromUnixTimeSeconds(59);
        var t1111111109 = DateTimeOffset.FromUnixTimeSeconds(1_111_111_109);
        var t2000000000 = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);

        Assert.Equal("287082", Rfc6238TotpService.ComputeTotpForTime(rfcSeedBase32, t59));
        Assert.Equal("081804", Rfc6238TotpService.ComputeTotpForTime(rfcSeedBase32, t1111111109));
        Assert.Equal("279037", Rfc6238TotpService.ComputeTotpForTime(rfcSeedBase32, t2000000000));

        // Phase 7.15 IPv6 NAT64, Teredo, and private 6to4 SSRF defense verification
        var urlValidator = new WebhookUrlValidator();
        Assert.True(urlValidator.IsBlockedIpAddress(IPAddress.Parse("64:ff9b::127.0.0.1")));
        Assert.True(urlValidator.IsBlockedIpAddress(IPAddress.Parse("2001:0000:4136:e378:8000:63bf:3fff:fdd2")));
        Assert.True(urlValidator.IsBlockedIpAddress(IPAddress.Parse("2002:7f00:0001::1")));
        Assert.True(urlValidator.IsBlockedIpAddress(IPAddress.Parse("2002:0a00:0001::1")));
        Assert.False(urlValidator.IsBlockedIpAddress(IPAddress.Parse("2002:0808:0808::1")));
    }

    private static MfaSecretProtector CreateSecretProtector(string envName, string? explicitKey)
    {
        var dict = new Dictionary<string, string?>();
        if (!string.IsNullOrWhiteSpace(explicitKey))
        {
            dict["Security:MfaEncryptionKey"] = explicitKey;
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
        var env = new StubHostEnvironment(envName);
        return new MfaSecretProtector(
            config,
            env,
            new StaticOptionsMonitor<MfaOptions>(new MfaOptions()),
            new StaticOptionsMonitor<WebhookSecretEncryptionOptions>(new WebhookSecretEncryptionOptions()));
    }

    private sealed class StubHostEnvironment(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "PaymentGateway.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable OnChange(Action<T, string?> listener) => NoopDisposable.Instance;

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class StubSendGridHttpFactory(
        Func<HttpRequestMessage, HttpResponseMessage> handler,
        Action<HttpRequestMessage>? onSend = null) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new StubHandler(handler, onSend), disposeHandler: true);

        private sealed class StubHandler(
            Func<HttpRequestMessage, HttpResponseMessage> handler,
            Action<HttpRequestMessage>? onSend) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                onSend?.Invoke(request);
                return Task.FromResult(handler(request));
            }
        }
    }
}

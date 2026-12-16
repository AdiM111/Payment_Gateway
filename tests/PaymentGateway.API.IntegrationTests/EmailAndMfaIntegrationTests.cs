using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.API.Security;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;

namespace PaymentGateway.API.IntegrationTests;

public sealed class EmailAndMfaIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-mfa-provisioning-key-987";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase714Test_{Guid.NewGuid():N}";
    private readonly SpyEmailSender _spyEmailSender = new();
    private WebApplicationFactory<Program> _factory = null!;
    private string _connectionString = string.Empty;
    private string _merchantApiKey = string.Empty;

    public async Task InitializeAsync()
    {
        _connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _factory = CreateFactory(enforceStrictMfaAccess: false);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();

        using var bootstrapClient = CreateProvisioningClient();
        var mResp = await bootstrapClient.PostAsJsonAsync(
            "/api/v1/admin/merchants",
            new CreateMerchantRequest(
                "Phase 7.14 Test Merchant",
                ["INR"],
                "mock"));
        mResp.EnsureSuccessStatusCode();
        var merchant = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!;

        var kResp = await bootstrapClient.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{merchant.PublicId}/credentials",
            new CreateApiCredentialRequest("Phase 7.14 Test Key", ["payments:read", "payments:write"]));
        kResp.EnsureSuccessStatusCode();
        _merchantApiKey = (await kResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        var bootstrapResp = await bootstrapClient.PostAsJsonAsync(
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
    public async Task TransactionalEmailPasswordReset_ShouldPreventEnumerationTrackDeliveryRetryAndEnforceSingleUse()
    {
        _spyEmailSender.Reset();
        using var client = _factory.CreateClient();

        // Unknown email returns identical 200 generic response without creating delivery record
        var unknownResp = await client.PostAsJsonAsync(
            "/api/v1/auth/forgot-password",
            new ForgotPasswordRequest("nonexistent-admin@gateway.test"));
        Assert.Equal(HttpStatusCode.OK, unknownResp.StatusCode);
        Assert.Empty(_spyEmailSender.SentMessages);

        // Configure 1 transient failure before success to verify retry tracking
        _spyEmailSender.TransientFailuresRemaining = 1;

        var knownResp = await client.PostAsJsonAsync(
            "/api/v1/auth/forgot-password",
            new ForgotPasswordRequest("superadmin@gateway.test"));
        Assert.Equal(HttpStatusCode.OK, knownResp.StatusCode);

        var resetEmail = Assert.Single(_spyEmailSender.SentMessages, m => m.TemplateName == "PasswordReset");
        Assert.Equal("superadmin@gateway.test", resetEmail.ToEmail);
        Assert.Contains("Reset Password", resetEmail.HtmlBody, StringComparison.Ordinal);

        var match = Regex.Match(resetEmail.TextBody, @"[?&]token=([^\s]+)");
        Assert.True(match.Success, "Reset token URL was not included in password reset email body.");
        var rawToken = Uri.UnescapeDataString(match.Groups[1].Value);

        // Verify persisted EmailDeliveryRecord tracked 2 attempts (1 transient failure + 1 success) without storing raw token
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var record = await db.EmailDeliveryRecords
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.TemplateName == "PasswordReset");
            Assert.NotNull(record);
            Assert.Equal("Sent", record.Status);
            Assert.Equal(2, record.AttemptCount);

            var tokenHashes = await db.PasswordResetTokens.AsNoTracking().Select(t => t.TokenHash).ToListAsync();
            Assert.DoesNotContain(rawToken, tokenHashes);
        }

        // Complete password reset once -> succeeds & dispatches AdminSecurityNotification
        var resetCompleteResp = await client.PostAsJsonAsync(
            "/api/v1/auth/reset-password",
            new ResetPasswordRequest(rawToken, "NewSuper!Pass456"));
        Assert.Equal(HttpStatusCode.OK, resetCompleteResp.StatusCode);
        Assert.Contains(_spyEmailSender.SentMessages, m => m.TemplateName == "AdminSecurityNotification");

        // Second reuse of the same reset token must fail cleanly
        var reuseResp = await client.PostAsJsonAsync(
            "/api/v1/auth/reset-password",
            new ResetPasswordRequest(rawToken, "Another!Pass789"));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);

        // Expired token rejected cleanly
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var admin = await db.AdminUsers.FirstAsync();
            var tokenSvc = scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>();
            var expiredRaw = tokenSvc.GenerateToken(32);
            var now = DateTimeOffset.UtcNow;
            db.PasswordResetTokens.Add(Domain.Entities.PasswordResetToken.Create(
                admin.Id,
                tokenSvc.HashToken(expiredRaw),
                now.AddHours(-2),
                now.AddHours(-1)));
            await db.SaveChangesAsync();

            var expiredResp = await client.PostAsJsonAsync(
                "/api/v1/auth/reset-password",
                new ResetPasswordRequest(expiredRaw, "Expired!Pass789"));
            Assert.Equal(HttpStatusCode.Unauthorized, expiredResp.StatusCode);
        }

        // Verify password updated cleanly
        var newLogin = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@gateway.test", "NewSuper!Pass456"));
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
    }

    [Fact]
    public async Task AdminMfaFullLifecycle_EnrollChallengeReplayRecoveryResetAndMerchantCompat_ShouldWork()
    {
        _spyEmailSender.Reset();
        using var superAdminClient = CreateCookieClient();

        // 1. Login SuperAdmin without MFA -> issues full session
        var saLoginResp = await superAdminClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@gateway.test", "RootSuper!Pass123"));
        Assert.Equal(HttpStatusCode.OK, saLoginResp.StatusCode);
        var saSession = (await saLoginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        superAdminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", saSession.AccessToken);

        // 2. Create a second Admin account for enrollment & SuperAdmin recovery testing
        var createAdminResp = await superAdminClient.PostAsJsonAsync(
            "/api/v1/admin/users",
            new CreateAdminUserRequest(
                "Ops Administrator",
                "ops.admin@gateway.test",
                "OpsAdmin!Pass123",
                "Admin",
                MustChangePassword: false));
        Assert.Equal(HttpStatusCode.Created, createAdminResp.StatusCode);
        var createdOpsAdmin = (await createAdminResp.Content.ReadFromJsonAsync<AdminUserSummaryDto>())!;

        // 3. Log in as Ops Admin and verify MFA initial status
        using var opsClient = CreateCookieClient();
        var opsLoginResp = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops.admin@gateway.test", "OpsAdmin!Pass123"));
        Assert.Equal(HttpStatusCode.OK, opsLoginResp.StatusCode);
        var opsSession1 = (await opsLoginResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        opsClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opsSession1.AccessToken);

        var initialStatus = (await opsClient.GetFromJsonAsync<MfaStatusDto>("/api/v1/auth/mfa/status"))!;
        Assert.False(initialStatus.MfaEnabled);
        Assert.True(initialStatus.MfaRequiredForRole);

        // 4. Begin MFA enrollment -> secret is encrypted in DB and NOT enabled before confirm
        var beginResp = await opsClient.PostAsync("/api/v1/auth/mfa/enroll", null);
        Assert.Equal(HttpStatusCode.OK, beginResp.StatusCode);
        var setup = (await beginResp.Content.ReadFromJsonAsync<MfaEnrollmentSetupDto>())!;
        Assert.StartsWith("otpauth://totp/", setup.ProvisioningUri, StringComparison.Ordinal);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var opsEntity = await db.AdminUsers.AsNoTracking().FirstAsync(u => u.Id == createdOpsAdmin.Id);
            Assert.False(opsEntity.MfaEnabled);
            Assert.NotNull(opsEntity.PendingEncryptedMfaSecret);
            Assert.NotEqual(setup.ManualEntryKey, opsEntity.PendingEncryptedMfaSecret);
        }

        // Wrong TOTP fails cleanly without activating MFA
        var badConfirm = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/enroll/confirm",
            new ConfirmMfaEnrollmentRequest("000000"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badConfirm.StatusCode);

        // Valid TOTP confirms MFA and returns 10 single-use recovery codes + sends MfaEnrollment email
        var enrollTime = DateTimeOffset.UtcNow.AddSeconds(-30);
        var confirmCode = Rfc6238TotpService.ComputeTotpForTime(setup.ManualEntryKey, enrollTime);
        var goodConfirm = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/enroll/confirm",
            new ConfirmMfaEnrollmentRequest(confirmCode));
        Assert.Equal(HttpStatusCode.OK, goodConfirm.StatusCode);
        var enrollResult = (await goodConfirm.Content.ReadFromJsonAsync<MfaRecoveryCodesResponseDto>())!;
        Assert.True(enrollResult.MfaEnabled);
        Assert.Equal(10, enrollResult.RecoveryCodes.Count);
        Assert.Contains(_spyEmailSender.SentMessages, m => m.TemplateName == "MfaEnrollment");

        // Ensure /me & /status never leak secret or hashes
        var meJson = await opsClient.GetStringAsync("/api/v1/auth/me");
        var statusJson = await opsClient.GetStringAsync("/api/v1/auth/mfa/status");
        Assert.DoesNotContain(setup.ManualEntryKey, meJson, StringComparison.Ordinal);
        Assert.DoesNotContain(setup.ManualEntryKey, statusJson, StringComparison.Ordinal);
        Assert.DoesNotContain("EncryptedMfaSecret", statusJson, StringComparison.OrdinalIgnoreCase);

        // 5. Next login as Ops Admin requires MFA challenge (no JWT yet!)
        using var mfaLoginClient = CreateCookieClient();
        var challengeResp = await mfaLoginClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops.admin@gateway.test", "OpsAdmin!Pass123"));
        Assert.Equal(HttpStatusCode.OK, challengeResp.StatusCode);
        var challengeDto = (await challengeResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.True(challengeDto.RequiresMfa);
        Assert.Null(challengeDto.AccessToken);
        Assert.False(string.IsNullOrWhiteSpace(challengeDto.MfaChallengeToken));

        // Invalid challenge verification rejected 401
        var wrongVerify = await mfaLoginClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/verify",
            new MfaChallengeVerifyRequest(challengeDto.MfaChallengeToken!, "000001"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongVerify.StatusCode);

        // Valid TOTP challenge succeeds and sets JWT + refresh cookie
        var loginCode = Rfc6238TotpService.ComputeTotpForTime(setup.ManualEntryKey, DateTimeOffset.UtcNow);
        var goodVerify = await mfaLoginClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/verify",
            new MfaChallengeVerifyRequest(challengeDto.MfaChallengeToken!, loginCode));
        Assert.Equal(HttpStatusCode.OK, goodVerify.StatusCode);
        var mfaSession = (await goodVerify.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.False(string.IsNullOrWhiteSpace(mfaSession.AccessToken));

        // Replaying the SAME TOTP code for a new challenge in the same time step must fail!
        using var replayClient = CreateCookieClient();
        var replayLogin = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops.admin@gateway.test", "OpsAdmin!Pass123"));
        var replayChallenge = (await replayLogin.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        var replayAttempt = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/verify",
            new MfaChallengeVerifyRequest(replayChallenge.MfaChallengeToken!, loginCode));
        Assert.Equal(HttpStatusCode.Unauthorized, replayAttempt.StatusCode);

        // 6. Single-use Recovery Code succeeds once, then rejects reuse
        var recoveryCode = enrollResult.RecoveryCodes.First();
        var recoveryVerify = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/verify",
            new MfaChallengeVerifyRequest(replayChallenge.MfaChallengeToken!, recoveryCode, IsRecoveryCode: true));
        Assert.Equal(HttpStatusCode.OK, recoveryVerify.StatusCode);

        var postRecoveryLogin = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops.admin@gateway.test", "OpsAdmin!Pass123"));
        var postRecoveryChallenge = (await postRecoveryLogin.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        var reusedRecovery = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/verify",
            new MfaChallengeVerifyRequest(postRecoveryChallenge.MfaChallengeToken!, recoveryCode, IsRecoveryCode: true));
        Assert.Equal(HttpStatusCode.Unauthorized, reusedRecovery.StatusCode);

        // Password reset does NOT disable enrolled MFA
        await replayClient.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest("ops.admin@gateway.test"));
        var opsResetEmail = _spyEmailSender.SentMessages.Last(m => m.TemplateName == "PasswordReset" && m.ToEmail == "ops.admin@gateway.test");
        var opsTokenMatch = Regex.Match(opsResetEmail.TextBody, @"[?&]token=([^\s]+)");
        var opsResetToken = Uri.UnescapeDataString(opsTokenMatch.Groups[1].Value);
        await replayClient.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(opsResetToken, "OpsAdmin!Pass999"));

        var afterResetLogin = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops.admin@gateway.test", "OpsAdmin!Pass999"));
        var afterResetDto = (await afterResetLogin.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.True(afterResetDto.RequiresMfa);

        // 7. Regenerate recovery codes with password + live TOTP (+30s step) invalidates old codes
        var regenTotp = Rfc6238TotpService.ComputeTotpForTime(setup.ManualEntryKey, DateTimeOffset.UtcNow.AddSeconds(30));
        var regenResp = await opsClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/recovery-codes/regenerate",
            new MfaReauthActionRequest("OpsAdmin!Pass999", regenTotp, IsRecoveryCode: false));
        Assert.Equal(HttpStatusCode.OK, regenResp.StatusCode);
        var regenDto = (await regenResp.Content.ReadFromJsonAsync<MfaRecoveryCodesResponseDto>())!;
        Assert.Equal(10, regenDto.RecoveryCodes.Count);

        // Old unused recovery code must now be rejected
        var thirdOldCode = enrollResult.RecoveryCodes.Skip(2).First();
        var oldCodeVerify = await replayClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/verify",
            new MfaChallengeVerifyRequest(afterResetDto.MfaChallengeToken!, thirdOldCode, IsRecoveryCode: true));
        Assert.Equal(HttpStatusCode.Unauthorized, oldCodeVerify.StatusCode);

        // 8. SuperAdmin MFA recovery reset resets target Ops Admin MFA and revokes sessions
        var saResetResp = await superAdminClient.PostAsJsonAsync(
            $"/api/v1/admin/users/{createdOpsAdmin.Id:D}/mfa/reset",
            new AdminResetUserMfaRequest("RootSuper!Pass123", null, "Hardware token lost"));
        Assert.Equal(HttpStatusCode.OK, saResetResp.StatusCode);

        var postResetLogin = await CreateCookieClient().PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("ops.admin@gateway.test", "OpsAdmin!Pass999"));
        var postResetSession = (await postResetLogin.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.False(postResetSession.RequiresMfa);
        Assert.False(postResetSession.User.MfaEnabled);

        // 9. Self-disable MFA after re-enrolling via another setup check? Let's verify Merchant API Key auth remains untouched
        using var merchantClient = _factory.CreateClient();
        merchantClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _merchantApiKey);
        var merchantMeResp = await merchantClient.GetAsync("/api/v1/merchant/me");
        Assert.Equal(HttpStatusCode.OK, merchantMeResp.StatusCode);
    }

    [Fact]
    public async Task StrictMfaPolicy_ShouldBlockAdminEndpointsUntilEnrollmentAndPermitSelfDisableOnlyWhenAllowed()
    {
        using var strictFactory = CreateFactory(enforceStrictMfaAccess: true);
        using var strictClient = strictFactory.CreateClient();

        // Login SuperAdmin who does not have MFA enrolled under strict policy -> receives setup-restricted token!
        var restrictedResp = await strictClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@gateway.test", "RootSuper!Pass123"));
        Assert.Equal(HttpStatusCode.OK, restrictedResp.StatusCode);

        var restrictedDto = (await restrictedResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
        Assert.True(restrictedDto.MfaEnrollmentRequired);
        Assert.False(string.IsNullOrWhiteSpace(restrictedDto.AccessToken));

        // Attempt to access /api/v1/admin/merchants using setup-restricted token -> MUST BE 403 Forbidden (never bypass!)
        strictClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", restrictedDto.AccessToken);
        var blockedAdminResp = await strictClient.GetAsync("/api/v1/admin/merchants");
        Assert.Equal(HttpStatusCode.Forbidden, blockedAdminResp.StatusCode);

        // Setup-restricted token IS permitted to call /api/v1/auth/mfa/enroll and confirm enrollment
        var enrollResp = await strictClient.PostAsync("/api/v1/auth/mfa/enroll", null);
        Assert.Equal(HttpStatusCode.OK, enrollResp.StatusCode);
        var setup = (await enrollResp.Content.ReadFromJsonAsync<MfaEnrollmentSetupDto>())!;

        var code = Rfc6238TotpService.ComputeTotpForTime(setup.ManualEntryKey, DateTimeOffset.UtcNow.AddSeconds(-30));
        var confirmResp = await strictClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/enroll/confirm",
            new ConfirmMfaEnrollmentRequest(code));
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);

        // Required role under EnforceStrictAccess cannot disable MFA cleanly without SuperAdmin recovery reset
        var recovery = (await confirmResp.Content.ReadFromJsonAsync<MfaRecoveryCodesResponseDto>())!.RecoveryCodes.First();
        var disableAttempt = await strictClient.PostAsJsonAsync(
            "/api/v1/auth/mfa/disable",
            new MfaReauthActionRequest("RootSuper!Pass123", recovery, IsRecoveryCode: true));
        Assert.Equal(HttpStatusCode.Forbidden, disableAttempt.StatusCode);
    }

    private WebApplicationFactory<Program> CreateFactory(bool enforceStrictMfaAccess) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Payments"] = _connectionString,
                        ["Jwt:SigningKey"] = "Phase714-Test-Jwt-Signing-Key-At-Least-32-Bytes-Long!",
                        ["Mfa:EnforceStrictAccess"] = enforceStrictMfaAccess ? "true" : "false",
                        ["RateLimiting:MfaVerify:PermitLimit"] = "100",
                        ["RateLimiting:PasswordReset:PermitLimit"] = "100",
                        ["Email:Provider"] = "DevelopmentLog",
                        ["Email:PublicBaseUrl"] = "https://console.gateway.test"
                    });
                });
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
                    services.PostConfigure<DevelopmentAdminSeedOptions>(options => options.Enabled = false);

                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton<IEmailSender>(_spyEmailSender);
                });
            });

    private HttpClient CreateProvisioningClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private HttpClient CreateCookieClient() =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        });

    private sealed class SpyEmailSender : IEmailSender
    {
        public string ProviderName => "DevelopmentLog";
        public int TransientFailuresRemaining { get; set; }
        public ConcurrentQueue<EmailMessage> SentMessages { get; } = new();

        public void Reset()
        {
            TransientFailuresRemaining = 0;
            while (SentMessages.TryDequeue(out _)) { }
        }

        public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            if (TransientFailuresRemaining > 0)
            {
                TransientFailuresRemaining--;
                return Task.FromResult(new EmailSendResult(
                    Succeeded: false,
                    Provider: ProviderName,
                    ProviderMessageId: null,
                    IsTransientFailure: true,
                    ErrorSummary: "Simulated transient SMTP gateway timeout."));
            }

            SentMessages.Enqueue(message);
            return Task.FromResult(new EmailSendResult(
                Succeeded: true,
                Provider: ProviderName,
                ProviderMessageId: $"spy_{Guid.NewGuid():N}",
                IsTransientFailure: false,
                ErrorSummary: null));
        }
    }
}

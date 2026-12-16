using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Extensions;
using PaymentGateway.Application;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;

namespace PaymentGateway.API.IntegrationTests;

public sealed class DevelopmentSuperAdminSeedTests : IAsyncLifetime
{
    private const string DevEmail = "seed.test.admin@gateway.test";
    private const string DevPassword = "SeedTest_Synthetic_Pass!99";
    private const string TestJwtKey = "Phase714-DevSeed-Test-Jwt-Signing-Key-32BytesMin!";
    private readonly string _databaseName = $"PaymentGatewayDb_DevSeedTest_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        _connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        using var factory = CreateFactory("Development", seedEnabled: false);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        using var factory = CreateFactory("Development", seedEnabled: false);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task DevelopmentStartup_ShouldCreateIdempotentSuperAdmin_PreserveExistingAdmins_AuthAndCompleteMfa()
    {
        // Pre-seed an unrelated existing admin account to verify existing admins remain untouched
        Guid existingAdminId;
        string existingPasswordHash;
        using (var setupFactory = CreateFactory("Development", seedEnabled: false))
        using (var scope = setupFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var (hash, salt) = hasher.HashPassword("ExistingOps!Pass123");
            var existing = AdminUser.Create(
                "Existing Ops Admin",
                "existing.admin@gateway.test",
                hash,
                salt,
                AdminRole.Admin,
                DateTimeOffset.UtcNow,
                mustChangePassword: false);
            db.AdminUsers.Add(existing);
            await db.SaveChangesAsync();
            existingAdminId = existing.Id;
            existingPasswordHash = existing.PasswordHash;
        }

        // First startup in Development creates default SuperAdmin via Program.cs hook
        using (var firstFactory = CreateFactory("Development", seedEnabled: true))
        using (var firstClient = firstFactory.CreateClient())
        {
            // Verify wrong password rejected
            var badLogin = await firstClient.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(DevEmail, "WrongPassword!999"));
            Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);

            // Verify correct default credentials authenticate successfully
            var okLogin = await firstClient.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(DevEmail, DevPassword));
            Assert.Equal(HttpStatusCode.OK, okLogin.StatusCode);
            var session = (await okLogin.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
            Assert.Equal("SuperAdmin", session.User.Role);
            Assert.Equal(DevEmail, session.User.Email);
            Assert.False(string.IsNullOrWhiteSpace(session.AccessToken));

            // Verify SuperAdmin authorization succeeds on admin users listing
            firstClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            var listResp = await firstClient.GetAsync("/api/v1/admin/users");
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            var users = (await listResp.Content.ReadFromJsonAsync<IReadOnlyCollection<AdminUserSummaryDto>>())!;
            Assert.Contains(users, u => u.Email == DevEmail && u.Role == "SuperAdmin" && u.IsActive);

            // Verify salted hash & zero plaintext password in DB or AuditEntries
            using var scope = firstFactory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var seeded = await db.AdminUsers.AsNoTracking().FirstAsync(u => u.Email == DevEmail);
            Assert.NotEqual(DevPassword, seeded.PasswordHash);
            Assert.StartsWith("v1$pbkdf2-sha512$", seeded.PasswordHash, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(seeded.PasswordSalt));

            var auditDetails = await db.AuditEntries.AsNoTracking().Select(a => a.Details ?? "").ToListAsync();
            Assert.DoesNotContain(auditDetails, d => d.Contains(DevPassword, StringComparison.Ordinal));

            // Verify existing admin account remained untouched
            var preserved = await db.AdminUsers.AsNoTracking().FirstAsync(u => u.Id == existingAdminId);
            Assert.Equal(existingPasswordHash, preserved.PasswordHash);

            // Verify Phase 7.14 MFA enrollment & TOTP / recovery-code verification still work on the seeded SuperAdmin
            var enrollResp = await firstClient.PostAsync("/api/v1/auth/mfa/enroll", null);
            Assert.Equal(HttpStatusCode.OK, enrollResp.StatusCode);
            var setup = (await enrollResp.Content.ReadFromJsonAsync<MfaEnrollmentSetupDto>())!;

            var totpConfirm = Rfc6238TotpService.ComputeTotpForTime(setup.ManualEntryKey, DateTimeOffset.UtcNow.AddSeconds(-30));
            var confirmResp = await firstClient.PostAsJsonAsync(
                "/api/v1/auth/mfa/enroll/confirm",
                new ConfirmMfaEnrollmentRequest(totpConfirm));
            Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
            var recoveryCodes = (await confirmResp.Content.ReadFromJsonAsync<MfaRecoveryCodesResponseDto>())!.RecoveryCodes;
            Assert.NotEmpty(recoveryCodes);

            using var mfaClient = firstFactory.CreateClient();
            var challengeResp = await mfaClient.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(DevEmail, DevPassword));
            var challenge = (await challengeResp.Content.ReadFromJsonAsync<AuthLoginResponseDto>())!;
            Assert.True(challenge.RequiresMfa);
            Assert.Null(challenge.AccessToken);

            var verifyResp = await mfaClient.PostAsJsonAsync(
                "/api/v1/auth/mfa/verify",
                new MfaChallengeVerifyRequest(challenge.MfaChallengeToken!, recoveryCodes.First(), IsRecoveryCode: true));
            Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);
        }

        // Simulate changing password on seeded account, then start a second host -> must NEVER create duplicate or overwrite password
        string modifiedHash;
        using (var midFactory = CreateFactory("Development", seedEnabled: false))
        using (var scope = midFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var user = await db.AdminUsers.FirstAsync(u => u.Email == DevEmail);
            var (newHash, newSalt) = hasher.HashPassword("CustomChanged!Pass2026");
            user.UpdatePassword(newHash, newSalt, DateTimeOffset.UtcNow, clearMustChange: true);
            await db.SaveChangesAsync();
            modifiedHash = user.PasswordHash;
        }

        using (var secondFactory = CreateFactory("Development", seedEnabled: true))
        using (var secondClient = secondFactory.CreateClient())
        {
            using var scope = secondFactory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var matches = await db.AdminUsers.AsNoTracking()
                .Where(u => u.NormalizedEmail == DevEmail.ToUpperInvariant())
                .ToListAsync();
            Assert.Single(matches);
            Assert.Equal(modifiedHash, matches[0].PasswordHash);

            var oldPassRejected = await secondClient.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(DevEmail, DevPassword));
            Assert.Equal(HttpStatusCode.Unauthorized, oldPassRejected.StatusCode);
        }
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task NonDevelopmentEnvironments_ShouldNeverSeedDefaultAdmin_AndConfigValidatorShouldRejectDevSeedSettings(string envName)
    {
        var aesKey = Convert.ToBase64String(new byte[32]);
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Payments"] = _connectionString,
                ["Jwt:SigningKey"] = TestJwtKey,
                ["Security:MerchantCredentialPepper"] = "prod-pepper-value",
                ["Security:WebhookSecretEncryptionKey"] = aesKey,
                ["Cors:AllowedOrigins:0"] = "https://admin.example.com",
                ["AdminAuth:AllowStaticProvisioningKey"] = "false",
                ["AdminAuth:RequireMfaInProduction"] = "true",
                ["AuthCookies:ForceSecureCookies"] = "true",
                ["Email:Provider"] = "SendGrid",
                ["Email:SenderEmail"] = "security@example.com",
                ["Email:PublicBaseUrl"] = "https://admin.example.com",
                ["Email:SendGrid:ApiKey"] = "SG.fake_key_value_for_config_test_only",
                ["DevSeedAdmin:Enabled"] = "true",
                ["DevSeedAdmin:Email"] = DevEmail,
                ["DevSeedAdmin:Password"] = DevPassword
            })
            .Build();

        services.AddSingleton<IConfiguration>(config);
        var hostEnv = new TestHostEnvironment(envName);
        services.AddSingleton<IHostEnvironment>(hostEnv);
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(config);
        services.AddApiServices(config);

        using var provider = services.BuildServiceProvider();
        var errors = ProductionConfigValidator.Validate(provider, hostEnv);
        Assert.Contains(errors, e => e.Contains("DevSeedAdmin", StringComparison.Ordinal));

        using var scope = provider.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<IDevelopmentAdminSeeder>();
        await seeder.SeedIfEligibleAsync();

        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var exists = await db.AdminUsers.AsNoTracking()
            .AnyAsync(u => u.NormalizedEmail == DevEmail.ToUpperInvariant());
        Assert.False(exists);
    }

    private WebApplicationFactory<Program> CreateFactory(string envName, bool seedEnabled) =>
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
                        ["RateLimiting:MfaVerify:PermitLimit"] = "100",
                        ["DevSeedAdmin:Enabled"] = seedEnabled ? "true" : "false",
                        ["DevSeedAdmin:FullName"] = "Local Development SuperAdmin",
                        ["DevSeedAdmin:Email"] = DevEmail,
                        ["DevSeedAdmin:Password"] = DevPassword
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

    private sealed class TestHostEnvironment(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "PaymentGateway.API";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

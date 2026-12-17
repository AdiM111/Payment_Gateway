using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Security;
using PaymentGateway.Infrastructure.Security;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.API.IntegrationTests;

public sealed class ProductionConfigurationTests
{
    [Fact]
    public void ProductionConfigValidator_ShouldRejectMissingSecretsAndPlaceholdersInProduction()
    {
        var services = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = "Server=<PROD_SQL_SERVER_HOST>;Database=Prod;Password=<PROD_DB_PASSWORD>;",
            ["Jwt:SigningKey"] = "",
            ["AdminAuth:AllowStaticProvisioningKey"] = "true",
            ["AuthCookies:ForceSecureCookies"] = "false"
        });

        var errors = ProductionConfigValidator.Validate(services, new TestHostEnvironment("Production"));

        Assert.Contains(errors, e => e.Contains("ConnectionStrings:Payments", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Jwt:SigningKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MerchantCredentialPepper", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("WebhookSecretEncryptionKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Cors:AllowedOrigins", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("AllowStaticProvisioningKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ForceSecureCookies", StringComparison.Ordinal));
    }

    [Fact]
    public void ProductionConfigValidator_ShouldPassWhenAllMandatoryProductionSettingsAreProvided()
    {
        var aesKey = Convert.ToBase64String(new byte[32]);
        var services = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = "Server=sql.internal;Database=PaymentGatewayDb_Prod;Encrypt=True;",
            ["Jwt:SigningKey"] = "0123456789abcdef0123456789abcdef_prod_key_entropy",
            ["Security:MerchantCredentialPepper"] = "prod-pepper-value",
            ["Security:WebhookSecretEncryptionKey"] = aesKey,
            ["Cors:AllowedOrigins:0"] = "https://admin.example.com",
            ["AdminAuth:AllowStaticProvisioningKey"] = "false",
            ["AdminAuth:RequireMfaInProduction"] = "true",
            ["AuthCookies:ForceSecureCookies"] = "true"
        });

        var errors = ProductionConfigValidator.Validate(services, new TestHostEnvironment("Production"));
        Assert.Empty(errors);
    }

    [Fact]
    public void ProductionConfigValidator_ShouldRejectPlaceholdersInStaging()
    {
        var services = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = "Server=<STAGING_SQL_SERVER_HOST>;Database=Staging;",
            ["Jwt:SigningKey"] = "short"
        });

        var errors = ProductionConfigValidator.Validate(services, new TestHostEnvironment("Staging"));

        Assert.Contains(errors, e => e.Contains("ConnectionStrings:Payments", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Jwt:SigningKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MerchantCredentialPepper", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("WebhookSecretEncryptionKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Cors:AllowedOrigins", StringComparison.Ordinal));
    }

    [Fact]
    public void ProductionConfigValidator_ShouldRejectDevSeedEmailOrPasswordOutsideDevelopment()
    {
        var aesKey = Convert.ToBase64String(new byte[32]);
        var services = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = "Server=sqlserver,1433;Database=PaymentGatewayDb_LocalStaging;Encrypt=True;",
            ["Jwt:SigningKey"] = "0123456789abcdef0123456789abcdef_staging_key_entropy",
            ["Security:MerchantCredentialPepper"] = "staging-pepper-value",
            ["Security:WebhookSecretEncryptionKey"] = aesKey,
            ["Cors:AllowedOrigins:0"] = "http://localhost:3001",
            ["DevSeedAdmin:Enabled"] = "false",
            ["DevSeedAdmin:Email"] = "accidental.dev@gateway.test"
        });

        var errors = ProductionConfigValidator.Validate(services, new TestHostEnvironment("Staging"));
        Assert.Contains(errors, e => e.Contains("DevSeedAdmin", StringComparison.Ordinal));
    }

    [Fact]
    public void ProductionConfigValidator_ShouldPassWhenValidStagingSettingsAreProvided()
    {
        var aesKey = Convert.ToBase64String(new byte[32]);
        var services = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = "Server=sqlserver,1433;Database=PaymentGatewayDb_Staging;Encrypt=True;",
            ["Jwt:SigningKey"] = "0123456789abcdef0123456789abcdef_staging_key_entropy",
            ["Security:MerchantCredentialPepper"] = "staging-pepper-value",
            ["Security:WebhookSecretEncryptionKey"] = aesKey,
            ["Cors:AllowedOrigins:0"] = "https://staging.example.com"
        });

        var errors = ProductionConfigValidator.Validate(services, new TestHostEnvironment("Staging"));
        Assert.Empty(errors);
    }

    private static ServiceProvider BuildServiceProvider(Dictionary<string, string?> values)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.SectionName));
        services.Configure<MerchantCredentialSecurityOptions>(config.GetSection(MerchantCredentialSecurityOptions.SectionName));
        services.Configure<WebhookSecretEncryptionOptions>(config.GetSection(WebhookSecretEncryptionOptions.SectionName));
        services.Configure<CorsOptions>(config.GetSection(CorsOptions.SectionName));
        services.Configure<AdminAuthOptions>(config.GetSection(AdminAuthOptions.SectionName));
        services.Configure<CookieAuthOptions>(config.GetSection(CookieAuthOptions.SectionName));
        services.Configure<DevelopmentAdminSeedOptions>(config.GetSection(DevelopmentAdminSeedOptions.SectionName));
        return services.BuildServiceProvider();
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "PaymentGateway.API";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

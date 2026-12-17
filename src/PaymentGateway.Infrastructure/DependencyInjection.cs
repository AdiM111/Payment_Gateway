using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Notifications;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Providers;
using PaymentGateway.Infrastructure.Security;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Infrastructure;

/// <summary>
/// Registers Infrastructure services, EF Core SQL Server persistence, and health checks.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<IClock, SystemClock>();
        services.Configure<ObservabilityOptions>(
            configuration.GetSection(ObservabilityOptions.SectionName));
        services.Configure<DatabaseBackupOptions>(
            configuration.GetSection(DatabaseBackupOptions.SectionName));
        services.AddSingleton<IApplicationLogStore, ApplicationLogStore>();
        services.AddSingleton<IApiMetricsTracker, ApiMetricsTracker>();
        services.AddSingleton<IDatabaseDiagnosticsTracker, DatabaseDiagnosticsTracker>();
        services.AddSingleton<ObservabilityDbCommandInterceptor>();
        services.AddTransient<CorrelationIdDelegatingHandler>();
        services.AddScoped<CorrelationContext>();
        services.AddScoped<ICorrelationContext>(sp => sp.GetRequiredService<CorrelationContext>());

        services.Configure<MerchantCredentialSecurityOptions>(
            configuration.GetSection(MerchantCredentialSecurityOptions.SectionName));
        services.Configure<JwtOptions>(
            configuration.GetSection(JwtOptions.SectionName));
        services.Configure<PasswordHashingOptions>(
            configuration.GetSection(PasswordHashingOptions.SectionName));
        services.Configure<LockoutOptions>(
            configuration.GetSection(LockoutOptions.SectionName));
        services.Configure<EmailOptions>(
            configuration.GetSection(EmailOptions.SectionName));
        services.Configure<MfaOptions>(options =>
        {
            configuration.GetSection(MfaOptions.SectionName).Bind(options);
            var explicitKey = configuration["Security:MfaEncryptionKey"];
            if (!string.IsNullOrWhiteSpace(explicitKey))
            {
                options.MfaEncryptionKey = explicitKey;
            }
        });
        services.Configure<DevelopmentAdminSeedOptions>(
            configuration.GetSection(DevelopmentAdminSeedOptions.SectionName));
        services.AddSingleton<IApiKeyGenerator, ApiKeyGenerator>();
        services.AddSingleton<IApiKeyHasher, ApiKeyHasher>();
        services.AddSingleton<ApiCredentialVerificationCache>();
        services.AddScoped<MerchantContext>();
        services.AddScoped<IMerchantContext>(sp => sp.GetRequiredService<MerchantContext>());
        services.AddScoped<IMerchantService, MerchantService>();
        services.AddScoped<IApiCredentialService, ApiCredentialService>();
        services.AddScoped<IPasswordHasher, AdminPasswordHasher>();
        services.AddSingleton<IOpaqueTokenService, OpaqueTokenService>();
        services.AddSingleton<MfaSecretProtector>();
        services.AddHttpClient(SendGridEmailSender.HttpClientName)
            .AddHttpMessageHandler<CorrelationIdDelegatingHandler>()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(5)
            });
        services.AddScoped<IEmailSender, DevelopmentEmailSender>();
        services.AddScoped<IEmailSender, SendGridEmailSender>();
        services.AddSingleton<ITransactionalEmailTemplateService, TransactionalEmailTemplateService>();
        services.AddScoped<TransactionalEmailDeliveryService>();
        services.AddScoped<IPasswordResetDispatcher>(sp => sp.GetRequiredService<TransactionalEmailDeliveryService>());
        services.AddScoped<ISecurityNotificationService>(sp => sp.GetRequiredService<TransactionalEmailDeliveryService>());
        services.AddScoped<IAdminAuthService, AdminAuthService>();
        services.AddScoped<IAdminMfaService, AdminMfaService>();
        services.AddScoped<IAdminUserService, AdminUserService>();
        services.AddScoped<IDevelopmentAdminSeeder, DevelopmentSuperAdminSeeder>();

        services.Configure<MockProviderOptions>(configuration.GetSection(MockProviderOptions.SectionName));
        services.Configure<RazorpayOptions>(configuration.GetSection(RazorpayOptions.SectionName));
        services.Configure<IdempotencyOptions>(configuration.GetSection(IdempotencyOptions.SectionName));
        services.Configure<ReturnUrlValidationOptions>(configuration.GetSection(ReturnUrlValidationOptions.SectionName));
        services.AddHttpClient(RazorpayPaymentProvider.HttpClientName)
            .AddHttpMessageHandler<CorrelationIdDelegatingHandler>()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(5)
            });
        services.AddSingleton<IPaymentProvider, MockPaymentProvider>();
        services.AddSingleton<IPaymentProvider, RazorpayPaymentProvider>();
        services.AddSingleton<IPaymentProviderResolver, PaymentProviderResolver>();
        services.AddSingleton<IProviderCheckoutSessionBuilder, RazorpayCheckoutSessionBuilder>();
        services.AddScoped<IIdempotencyService, IdempotencyService>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IAdminPaymentQueryService, AdminPaymentQueryService>();
        services.AddScoped<IRefundService, RefundService>();
        services.AddScoped<IAdminRefundQueryService, AdminRefundQueryService>();

        services.AddSingleton<IGatewayMetrics, GatewayMetrics>();
        services.Configure<MockWebhookOptions>(configuration.GetSection(MockWebhookOptions.SectionName));
        services.Configure<WebhookSecretEncryptionOptions>(configuration.GetSection(WebhookSecretEncryptionOptions.SectionName));
        services.Configure<WebhookDeliveryOptions>(configuration.GetSection(WebhookDeliveryOptions.SectionName));
        services.Configure<ReconciliationOptions>(configuration.GetSection(ReconciliationOptions.SectionName));

        services.AddSingleton<IProviderWebhookHandler, MockProviderWebhookHandler>();
        services.AddSingleton<IProviderWebhookHandler, RazorpayWebhookHandler>();
        services.AddScoped<IInboundWebhookService, InboundWebhookService>();
        services.AddScoped<IWebhookSecretStore, ManagedWebhookSecretStore>();
        services.AddSingleton<IWebhookSigner, WebhookSigner>();
        services.AddSingleton<IWebhookUrlValidator, WebhookUrlValidator>();

        services.AddHttpClient(SsrfSafeWebhookHttpSender.HttpClientName)
            .AddHttpMessageHandler<CorrelationIdDelegatingHandler>()
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var validator = sp.GetRequiredService<IWebhookUrlValidator>();
                return SsrfSafeWebhookHttpSender.CreateSsrfSafeHandler(validator, TimeSpan.FromSeconds(5));
            });

        services.AddScoped<IWebhookHttpSender, SsrfSafeWebhookHttpSender>();
        services.AddScoped<IMerchantWebhookService, MerchantWebhookService>();
        services.AddScoped<IAdminWebhookService, AdminWebhookService>();
        services.AddScoped<IAdminApiCredentialQueryService, AdminApiCredentialQueryService>();
        services.AddScoped<IAdminMonitoringService, AdminMonitoringService>();
        services.AddScoped<IAdminObservabilityService, AdminObservabilityService>();
        services.AddScoped<IAdminDashboardService, AdminDashboardService>();
        services.AddScoped<IOutboxProcessor, OutboxProcessor>();
        services.AddScoped<IWebhookDeliveryProcessor, WebhookDeliveryProcessor>();
        services.AddScoped<IReconciliationProcessor, ReconciliationProcessor>();
        services.AddScoped<IWorkerHeartbeatRecorder, WorkerHeartbeatRecorder>();

        var connectionString = configuration.GetConnectionString("Payments");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Payments is missing. Configure it via appsettings or environment variables.");
        }

        services.AddDbContext<PaymentGatewayDbContext>((sp, options) =>
        {
            options.UseSqlServer(connectionString, sqlOptions =>
            {
                sqlOptions.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName);
                sqlOptions.EnableRetryOnFailure(
                    maxRetryCount: 3,
                    maxRetryDelay: TimeSpan.FromSeconds(5),
                    errorNumbersToAdd: null);
                sqlOptions.CommandTimeout(15);
            });
            options.AddInterceptors(sp.GetRequiredService<ObservabilityDbCommandInterceptor>());
        });

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<PaymentGatewayDbContext>());
        services.AddScoped<IOutboxWriter>(sp => sp.GetRequiredService<PaymentGatewayDbContext>());
        services.AddScoped<IAuditRecorder>(sp => sp.GetRequiredService<PaymentGatewayDbContext>());
        services.AddScoped<IDatabaseBackupService, SqlServerDatabaseBackupService>();
        services.AddScoped<IFinancialControlsService, SqlServerFinancialControlsService>();

        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy("Process is running."), tags: ["live"])
            .AddDbContextCheck<PaymentGatewayDbContext>(
                name: "sqlserver",
                failureStatus: HealthStatus.Unhealthy,
                tags: ["ready"]);

        return services;
    }

    private sealed class SystemClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}

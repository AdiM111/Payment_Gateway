using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using PaymentGateway.API.Security;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Configurations;

public static class RateLimitPolicies
{
    public const string PaymentCreate = "PaymentCreate";
    public const string RefundCreate = "RefundCreate";
    public const string CredentialManage = "CredentialManage";
    public const string AuthLogin = "AuthLogin";
    public const string PasswordReset = "PasswordReset";
    public const string MfaVerify = "MfaVerify";
    public const string WebhookInbound = "WebhookInbound";
}

public sealed class PaymentRateLimitingOptions
{
    public const string SectionName = "RateLimiting:PaymentCreate";

    public int PermitLimit { get; set; } = 60;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class RefundRateLimitingOptions
{
    public const string SectionName = "RateLimiting:RefundCreate";

    public int PermitLimit { get; set; } = 30;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class CredentialManageRateLimitingOptions
{
    public const string SectionName = "RateLimiting:CredentialManage";

    public int PermitLimit { get; set; } = 30;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class AuthLoginRateLimitingOptions
{
    public const string SectionName = "RateLimiting:AuthLogin";

    public int PermitLimit { get; set; } = 15;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class PasswordResetRateLimitingOptions
{
    public const string SectionName = "RateLimiting:PasswordReset";

    public int PermitLimit { get; set; } = 10;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class MfaVerifyRateLimitingOptions
{
    public const string SectionName = "RateLimiting:MfaVerify";

    public int PermitLimit { get; set; } = 10;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class WebhookInboundRateLimitingOptions
{
    public const string SectionName = "RateLimiting:WebhookInbound";

    public int PermitLimit { get; set; } = 120;

    public int WindowSeconds { get; set; } = 60;
}

public static class RateLimitingConfiguration
{
    public static IServiceCollection AddGatewayRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<PaymentRateLimitingOptions>(configuration.GetSection(PaymentRateLimitingOptions.SectionName));
        services.Configure<RefundRateLimitingOptions>(configuration.GetSection(RefundRateLimitingOptions.SectionName));
        services.Configure<CredentialManageRateLimitingOptions>(configuration.GetSection(CredentialManageRateLimitingOptions.SectionName));
        services.Configure<AuthLoginRateLimitingOptions>(configuration.GetSection(AuthLoginRateLimitingOptions.SectionName));
        services.Configure<PasswordResetRateLimitingOptions>(configuration.GetSection(PasswordResetRateLimitingOptions.SectionName));
        services.Configure<MfaVerifyRateLimitingOptions>(configuration.GetSection(MfaVerifyRateLimitingOptions.SectionName));
        services.Configure<WebhookInboundRateLimitingOptions>(configuration.GetSection(WebhookInboundRateLimitingOptions.SectionName));

        services.AddRateLimiter(rateLimiterOptions =>
        {
            rateLimiterOptions.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            rateLimiterOptions.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.ContentType = "application/problem+json";
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                }

                var correlationId = context.HttpContext.RequestServices
                    .GetService<ICorrelationContext>()?.CorrelationId
                    ?? context.HttpContext.TraceIdentifier;

                var problem = new ProblemDetails
                {
                    Type = "https://tools.ietf.org/html/rfc6585#section-4",
                    Title = "Rate limit exceeded.",
                    Detail = "Too many payment requests were sent in the configured time window. Retry later.",
                    Status = StatusCodes.Status429TooManyRequests,
                    Instance = context.HttpContext.Request.Path
                };
                problem.Extensions["correlationId"] = correlationId;

                await context.HttpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
            };

            rateLimiterOptions.AddPolicy(RateLimitPolicies.PaymentCreate, httpContext =>
            {
                var merchantKey = httpContext.User.FindFirst(AuthConstants.Claims.MerchantPublicId)?.Value
                    ?? httpContext.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<PaymentRateLimitingOptions>>().CurrentValue;

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"merchant:pay:{merchantKey}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            rateLimiterOptions.AddPolicy(RateLimitPolicies.RefundCreate, httpContext =>
            {
                var merchantKey = httpContext.User.FindFirst(AuthConstants.Claims.MerchantPublicId)?.Value
                    ?? httpContext.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<RefundRateLimitingOptions>>().CurrentValue;

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"merchant:ref:{merchantKey}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            rateLimiterOptions.AddPolicy(RateLimitPolicies.CredentialManage, httpContext =>
            {
                var actorKey = httpContext.User.Identity?.Name
                    ?? httpContext.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<CredentialManageRateLimitingOptions>>().CurrentValue;

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"admin:cred:{actorKey}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            rateLimiterOptions.AddPolicy(RateLimitPolicies.AuthLogin, httpContext =>
            {
                var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<AuthLoginRateLimitingOptions>>().CurrentValue;
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"auth:login:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            rateLimiterOptions.AddPolicy(RateLimitPolicies.PasswordReset, httpContext =>
            {
                var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<PasswordResetRateLimitingOptions>>().CurrentValue;
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"auth:reset:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            rateLimiterOptions.AddPolicy(RateLimitPolicies.MfaVerify, httpContext =>
            {
                var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<MfaVerifyRateLimitingOptions>>().CurrentValue;
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"auth:mfa:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            rateLimiterOptions.AddPolicy(RateLimitPolicies.WebhookInbound, httpContext =>
            {
                var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var cfg = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<WebhookInboundRateLimitingOptions>>().CurrentValue;
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"webhook:in:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, cfg.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, cfg.WindowSeconds)),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });
        });

        return services;
    }
}

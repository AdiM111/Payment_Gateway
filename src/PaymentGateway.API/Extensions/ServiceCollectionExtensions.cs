using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using PaymentGateway.API.Configurations;
using PaymentGateway.API.Filters;
using PaymentGateway.API.Security;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Security;

namespace PaymentGateway.API.Extensions;

/// <summary>
/// Composition-root service registration for the Payment Gateway API layer.
/// </summary>
public static class ServiceCollectionExtensions
{
    public const string FrontendCorsPolicy = "FrontendCors";

    public static IServiceCollection AddApiServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<CorsOptions>(configuration.GetSection(CorsOptions.SectionName));
        services.Configure<AdminAuthOptions>(configuration.GetSection(AdminAuthOptions.SectionName));
        services.Configure<CookieAuthOptions>(configuration.GetSection(CookieAuthOptions.SectionName));

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders =
                ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = configuration.GetValue<int?>("ReverseProxy:ForwardLimit") ?? 2;

            // Only clear default loopback restrictions when running behind trusted ingress/Docker proxy
            if (configuration.GetValue<bool>("ReverseProxy:TrustProxyHeaders"))
            {
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            }
        });

        var corsOptions = configuration.GetSection(CorsOptions.SectionName).Get<CorsOptions>() ?? new CorsOptions();

        services.AddCors(options =>
        {
            options.AddPolicy(FrontendCorsPolicy, policy =>
            {
                if (corsOptions.AllowedOrigins.Length > 0)
                {
                    policy
                        .WithOrigins(corsOptions.AllowedOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .AllowCredentials()
                        .WithExposedHeaders("X-Correlation-Id");
                }
            });
        });

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = AuthConstants.MerchantScheme;
                options.DefaultChallengeScheme = AuthConstants.MerchantScheme;
            })
            .AddScheme<AuthenticationSchemeOptions, MerchantAuthenticationHandler>(
                AuthConstants.MerchantScheme,
                _ => { })
            .AddScheme<AuthenticationSchemeOptions, AdminAuthenticationHandler>(
                AuthConstants.AdminProvisioningScheme,
                _ => { })
            .AddJwtBearer(AuthConstants.AdminJwtScheme, _ => { })
            .AddPolicyScheme(AuthConstants.AdminScheme, "Combined Admin Auth", options =>
            {
                options.ForwardDefaultSelector = context =>
                {
                    if (context.Request.Headers.ContainsKey(AuthConstants.Headers.AdminKey))
                    {
                        return AuthConstants.AdminProvisioningScheme;
                    }

                    var authHeader = context.Request.Headers[AuthConstants.Headers.Authorization].FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(authHeader) &&
                        authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    {
                        return AuthConstants.AdminJwtScheme;
                    }

                    return AuthConstants.AdminProvisioningScheme;
                };
            });

        services.AddOptions<JwtBearerOptions>(AuthConstants.AdminJwtScheme)
            .Configure<IOptionsMonitor<JwtOptions>>((jwtBearerOptions, jwtOptionsMonitor) =>
            {
                jwtBearerOptions.RequireHttpsMetadata = false;
                jwtBearerOptions.SaveToken = false;
                jwtBearerOptions.MapInboundClaims = false;

                var initial = jwtOptionsMonitor.CurrentValue;
                jwtBearerOptions.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = initial.Issuer,
                    ValidateAudience = true,
                    ValidAudience = initial.Audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromSeconds(10),
                    NameClaimType = "name",
                    RoleClaimType = "role",
                    IssuerSigningKeyResolver = (_, _, _, _) =>
                    {
                        var key = jwtOptionsMonitor.CurrentValue.SigningKey;
                        if (string.IsNullOrWhiteSpace(key) || Encoding.UTF8.GetByteCount(key) < 32)
                        {
                            return [];
                        }

                        return [new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key))];
                    }
                };

                jwtBearerOptions.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var tokenType = context.Principal?.FindFirst(AuthConstants.Claims.TokenType)?.Value;
                        if (!string.Equals(tokenType, "admin_access", StringComparison.Ordinal) &&
                            !string.Equals(tokenType, "admin_mfa_setup", StringComparison.Ordinal))
                        {
                            context.Fail("Invalid token type.");
                            return;
                        }

                        var sub = context.Principal?.FindFirst("sub")?.Value
                            ?? context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                        if (!Guid.TryParse(sub, out var userId))
                        {
                            context.Fail("Invalid user subject claim.");
                            return;
                        }

                        var db = context.HttpContext.RequestServices.GetRequiredService<PaymentGatewayDbContext>();
                        var isActive = await db.AdminUsers
                            .AsNoTracking()
                            .AnyAsync(u => u.Id == userId && u.IsActive, context.HttpContext.RequestAborted);

                        if (!isActive)
                        {
                            context.Fail("Admin account is inactive or missing.");
                        }
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.ContentType = "application/problem+json";

                        var correlationId = context.HttpContext.RequestServices
                            .GetService<ICorrelationContext>()?.CorrelationId
                            ?? context.HttpContext.TraceIdentifier;

                        var problem = new ProblemDetails
                        {
                            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.2",
                            Title = "Admin authentication required.",
                            Detail = "Provide a valid Admin Bearer JWT or authorized provisioning key.",
                            Status = StatusCodes.Status401Unauthorized,
                            Instance = context.Request.Path
                        };
                        problem.Extensions["correlationId"] = correlationId;
                        await context.Response.WriteAsJsonAsync(problem);
                    },
                    OnForbidden = async context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        context.Response.ContentType = "application/problem+json";

                        var correlationId = context.HttpContext.RequestServices
                            .GetService<ICorrelationContext>()?.CorrelationId
                            ?? context.HttpContext.TraceIdentifier;

                        var problem = new ProblemDetails
                        {
                            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                            Title = "Admin access forbidden.",
                            Detail = "Your role does not permit this administrative operation.",
                            Status = StatusCodes.Status403Forbidden,
                            Instance = context.Request.Path
                        };
                        problem.Extensions["correlationId"] = correlationId;
                        await context.Response.WriteAsJsonAsync(problem);
                    }
                };
            });

        services.AddSingleton<IAuthorizationHandler, ScopeAuthorizationHandler>();

        services.AddAuthorization(options =>
        {
            static bool NotMfaSetupToken(AuthorizationHandlerContext context) =>
                !string.Equals(
                    context.User.FindFirst(AuthConstants.Claims.TokenType)?.Value,
                    "admin_mfa_setup",
                    StringComparison.Ordinal);

            options.AddPolicy(AuthConstants.Policies.AdminSuperAdmin, policy =>
            {
                policy.AddAuthenticationSchemes(AuthConstants.AdminScheme);
                policy.RequireAuthenticatedUser();
                policy.RequireRole("SuperAdmin");
                policy.RequireAssertion(NotMfaSetupToken);
            });

            options.AddPolicy(AuthConstants.Policies.AdminWrite, policy =>
            {
                policy.AddAuthenticationSchemes(AuthConstants.AdminScheme);
                policy.RequireAuthenticatedUser();
                policy.RequireRole("SuperAdmin", "Admin");
                policy.RequireAssertion(NotMfaSetupToken);
            });

            options.AddPolicy(AuthConstants.Policies.AdminOnly, policy =>
            {
                policy.AddAuthenticationSchemes(AuthConstants.AdminScheme);
                policy.RequireAuthenticatedUser();
                policy.RequireRole("SuperAdmin", "Admin");
                policy.RequireAssertion(NotMfaSetupToken);
            });

            options.AddPolicy(AuthConstants.Policies.AdminSupport, policy =>
            {
                policy.AddAuthenticationSchemes(AuthConstants.AdminScheme);
                policy.RequireAuthenticatedUser();
                policy.RequireRole("SuperAdmin", "Admin", "Support");
                policy.RequireAssertion(NotMfaSetupToken);
            });

            options.AddPolicy(AuthConstants.Policies.AdminRead, policy =>
            {
                policy.AddAuthenticationSchemes(AuthConstants.AdminScheme);
                policy.RequireAuthenticatedUser();
                policy.RequireRole("SuperAdmin", "Admin", "Support", "ReadOnly");
                policy.RequireAssertion(NotMfaSetupToken);
            });

            foreach (var scope in GatewayScopes.All)
            {
                options.AddPolicy($"Scope:{scope}", policy =>
                {
                    policy.AddAuthenticationSchemes(AuthConstants.MerchantScheme);
                    policy.RequireAuthenticatedUser();
                    policy.Requirements.Add(new ScopeRequirement(scope));
                });
            }
        });

        services.Configure<RouteOptions>(options =>
        {
            options.LowercaseUrls = true;
        });

        services.AddControllers(options =>
        {
            options.Filters.Add<ValidateModelStateFilter>();
        });

        services.AddProblemDetails();
        services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(30),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
            };
            options.AddPolicy("health", new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(10),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
            });
            options.AddPolicy("payment-mutation", new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(45),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
            });
            options.AddPolicy("webhook-inbound", new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(15),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
            });
        });
        services.AddGatewayRateLimiting(configuration);
        services.AddGatewayApiVersioning();
        services.AddGatewaySwagger();
        services.AddGatewayOpenTelemetry(
            configuration,
            "PaymentGateway.API",
            tracing => tracing.AddAspNetCoreInstrumentation(options =>
            {
                options.RecordException = false;
                options.Filter = httpContext =>
                    !httpContext.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);
                options.EnrichWithHttpRequest = (activity, httpRequest) =>
                {
                    activity.SetTag("url.path", httpRequest.Path.Value);
                    activity.SetTag("correlation.id", httpRequest.HttpContext.TraceIdentifier);
                };
            }),
            metrics => metrics.AddAspNetCoreInstrumentation());

        return services;
    }
}

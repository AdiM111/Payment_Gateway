using Asp.Versioning;
using Microsoft.Extensions.DependencyInjection;

namespace PaymentGateway.API.Configurations;

/// <summary>
/// Configures URL/header API versioning readiness for /api/v1 endpoints.
/// </summary>
public static class ApiVersioningConfiguration
{
    public static IServiceCollection AddGatewayApiVersioning(this IServiceCollection services)
    {
        services
            .AddApiVersioning(options =>
            {
                options.DefaultApiVersion = new ApiVersion(1, 0);
                options.AssumeDefaultVersionWhenUnspecified = true;
                options.ReportApiVersions = true;
                options.ApiVersionReader = new UrlSegmentApiVersionReader();
            })
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });

        return services;
    }
}

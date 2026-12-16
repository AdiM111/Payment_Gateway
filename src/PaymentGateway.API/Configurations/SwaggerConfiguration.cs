using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using PaymentGateway.API.Security;

namespace PaymentGateway.API.Configurations;

/// <summary>
/// Configures Swagger / OpenAPI document generation and authentication definitions.
/// </summary>
public static class SwaggerConfiguration
{
    public static IServiceCollection AddGatewaySwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Payment Gateway API",
                Version = "v1",
                Description = "Payment orchestration API with Merchant API Key and Admin Provisioning authentication. Development mode uses a simulated Mock Payment Provider (no real money movement)."
            });

            var xmlFile = $"{typeof(SwaggerConfiguration).Assembly.GetName().Name}.xml";
            var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
            if (File.Exists(xmlPath))
            {
                options.IncludeXmlComments(xmlPath);
            }

            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = AuthConstants.Headers.Authorization,
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "API Key",
                In = ParameterLocation.Header,
                Description = "Enter your merchant API key (e.g., pg_test_xxxx.yyyy)."
            });

            options.AddSecurityDefinition("AdminKey", new OpenApiSecurityScheme
            {
                Name = AuthConstants.Headers.AdminKey,
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Description = "Enter the development admin provisioning key configured via User Secrets or AdminAuth__ProvisioningKey."
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("AdminKey", document)] = []
            });
        });

        return services;
    }
}

using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Configures OpenTelemetry tracing and runtime/application metrics without requiring
/// external cloud collectors or exposing payment secrets/query strings.
/// </summary>
public static class OpenTelemetryRegistration
{
    public static readonly ActivitySource GatewayActivitySource = new("PaymentGateway", "1.0.0");

    public static IServiceCollection AddGatewayOpenTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        var obs = configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>()
            ?? new ObservabilityOptions();

        var otlpEndpoint = obs.OtlpEndpoint;
        Uri? otlpUri = null;
        if (string.IsNullOrWhiteSpace(otlpEndpoint) || !Uri.TryCreate(otlpEndpoint, UriKind.Absolute, out otlpUri))
        {
            otlpUri = null;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: serviceName,
                serviceVersion: "1.0.0"))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(GatewayActivitySource.Name)
                    .AddSource("Microsoft.EntityFrameworkCore")
                    .AddHttpClientInstrumentation(options =>
                    {
                        options.RecordException = false;
                        options.EnrichWithHttpRequestMessage = (activity, request) =>
                        {
                            // Strip query parameters from URLs to avoid secret/token leakage in spans
                            if (request.RequestUri is not null)
                            {
                                activity.SetTag("url.path", request.RequestUri.AbsolutePath);
                                activity.SetTag("server.address", request.RequestUri.Host);
                            }
                        };
                    });

                configureTracing?.Invoke(tracing);

                if (otlpUri is not null)
                {
                    tracing.AddOtlpExporter(exporter => exporter.Endpoint = otlpUri);
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(GatewayMetrics.MeterName)
                    .AddMeter(ApiMetricsTracker.HttpMeterName)
                    .AddRuntimeInstrumentation()
                    .AddHttpClientInstrumentation();

                configureMetrics?.Invoke(metrics);

                if (otlpUri is not null)
                {
                    metrics.AddOtlpExporter(exporter => exporter.Endpoint = otlpUri);
                }
            });

        return services;
    }
}

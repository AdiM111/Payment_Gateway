using System.Diagnostics;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;

namespace PaymentGateway.API.Middleware;

/// <summary>
/// Captures low-cardinality API HTTP request performance metrics, status distribution,
/// error counts, and slow-request warnings without logging query parameters or bodies.
/// </summary>
public sealed class ApiPerformanceMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IApiMetricsTracker _metricsTracker;
    private readonly IOptionsMonitor<ObservabilityOptions> _options;
    private readonly ILogger<ApiPerformanceMiddleware> _logger;

    public ApiPerformanceMiddleware(
        RequestDelegate next,
        IApiMetricsTracker metricsTracker,
        IOptionsMonitor<ObservabilityOptions> options,
        ILogger<ApiPerformanceMiddleware> logger)
    {
        _next = next;
        _metricsTracker = metricsTracker;
        _options = options;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var unhandledError = false;

        try
        {
            await _next(context);
        }
        catch
        {
            unhandledError = true;
            throw;
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var statusCode = unhandledError ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
            var routeTemplate = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                ?? NormalizeFallbackRoute(context.Request.Path.Value);

            var isError = unhandledError || statusCode >= 500;
            _metricsTracker.RecordRequest(
                context.Request.Method,
                routeTemplate,
                statusCode,
                elapsedMs,
                isError);

            var slowThresholdMs = Math.Max(10d, _options.CurrentValue.SlowRequestThresholdMs);
            if (elapsedMs >= slowThresholdMs)
            {
                _logger.LogWarning(
                    "Slow HTTP request {Method} {RouteTemplate} responded {StatusCode} in {DurationMs:0.0} ms (threshold={ThresholdMs:0} ms). CorrelationId={CorrelationId}",
                    context.Request.Method,
                    routeTemplate,
                    statusCode,
                    elapsedMs,
                    slowThresholdMs,
                    context.TraceIdentifier);
            }
        }
    }

    private static string NormalizeFallbackRoute(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        if (path.StartsWith("/health/", StringComparison.OrdinalIgnoreCase))
        {
            return path.ToLowerInvariant();
        }

        return "/unmatched";
    }
}

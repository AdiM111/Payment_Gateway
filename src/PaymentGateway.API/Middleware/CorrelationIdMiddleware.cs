using System.Text.RegularExpressions;
using PaymentGateway.Infrastructure.Logging;
using Serilog.Context;

namespace PaymentGateway.API.Middleware;

/// <summary>
/// Reads or generates an X-Correlation-Id for every HTTP request and attaches it to logs and responses.
/// </summary>
public sealed partial class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";

    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, CorrelationContext correlationContext)
    {
        var incoming = context.Request.Headers[HeaderName].FirstOrDefault();
        var correlationId = IsValidCorrelationId(incoming)
            ? incoming!
            : Guid.NewGuid().ToString("N");

        correlationContext.SetCorrelationId(correlationId);
        context.TraceIdentifier = correlationId;

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            await _next(context);
        }
    }

    private static bool IsValidCorrelationId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 64 &&
        SafeCorrelationRegex().IsMatch(value);

    [GeneratedRegex("^[a-zA-Z0-9._-]+$")]
    private static partial Regex SafeCorrelationRegex();
}

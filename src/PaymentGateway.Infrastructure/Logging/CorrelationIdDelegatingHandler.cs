using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Propagates the current request or background cycle correlation ID via X-Correlation-Id
/// on outbound HTTP calls (PSP adapters, email delivery, and merchant webhooks).
/// </summary>
public sealed class CorrelationIdDelegatingHandler : DelegatingHandler
{
    public const string HeaderName = "X-Correlation-Id";

    private readonly IServiceProvider _serviceProvider;

    public CorrelationIdDelegatingHandler(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (!request.Headers.Contains(HeaderName))
        {
            string? correlationId = null;

            if (Activity.Current?.GetTagItem("correlation.id") is string activityTag &&
                !string.IsNullOrWhiteSpace(activityTag))
            {
                correlationId = activityTag;
            }
            else
            {
                correlationId = Activity.Current?.GetBaggageItem("correlation.id");
            }

            if (string.IsNullOrWhiteSpace(correlationId))
            {
                correlationId = _serviceProvider.GetService<ICorrelationContext>()?.CorrelationId;
            }

            if (!string.IsNullOrWhiteSpace(correlationId))
            {
                request.Headers.TryAddWithoutValidation(HeaderName, correlationId);
            }
        }

        return base.SendAsync(request, cancellationToken);
    }
}

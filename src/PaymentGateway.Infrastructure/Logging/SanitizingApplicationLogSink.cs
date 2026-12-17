using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Non-blocking Serilog sink forwarding sanitized log events into the bounded IApplicationLogStore.
/// </summary>
public sealed class SanitizingApplicationLogSink : ILogEventSink
{
    private readonly IApplicationLogStore _store;
    private readonly string _applicationName;
    private readonly string _environmentName;

    public SanitizingApplicationLogSink(
        IApplicationLogStore store,
        string applicationName,
        string environmentName)
    {
        _store = store;
        _applicationName = applicationName;
        _environmentName = environmentName;
    }

    public void Emit(LogEvent logEvent)
    {
        try
        {
            var level = logEvent.Level switch
            {
                LogEventLevel.Verbose => "Trace",
                LogEventLevel.Debug => "Debug",
                LogEventLevel.Warning => "Warning",
                LogEventLevel.Error => "Error",
                LogEventLevel.Fatal => "Critical",
                _ => "Information"
            };

            var correlationId = GetScalarString(logEvent, "CorrelationId");
            var category = ApplicationLogStore.ShortCategory(GetScalarString(logEvent, "SourceContext"));
            var rawMessage = logEvent.RenderMessage();
            var sanitizedMessage = DiagnosticSanitizer.SanitizeText(rawMessage, 500) ?? "(empty)";
            var exceptionSummary = DiagnosticSanitizer.SanitizeException(logEvent.Exception, 400);

            var id = $"m_{logEvent.Timestamp.UtcTicks}_{Guid.NewGuid():N}"[..36];
            _store.Add(new AdminApplicationLogEntryDto(
                id,
                logEvent.Timestamp.ToUniversalTime(),
                level,
                GetScalarString(logEvent, "Application") ?? _applicationName,
                GetScalarString(logEvent, "Environment") ?? _environmentName,
                DiagnosticSanitizer.SanitizeText(correlationId, 64),
                category,
                sanitizedMessage,
                exceptionSummary));
        }
        catch
        {
            // Logging sink must never throw or interrupt request/payment execution
        }
    }

    private static string? GetScalarString(LogEvent logEvent, string propertyName)
    {
        if (logEvent.Properties.TryGetValue(propertyName, out var prop) &&
            prop is ScalarValue scalar &&
            scalar.Value is not null)
        {
            return scalar.Value.ToString();
        }

        return null;
    }
}

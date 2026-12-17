using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Logging;

public sealed class DatabaseDiagnosticsTracker : IDatabaseDiagnosticsTracker
{
    private readonly Lock _lock = new();
    private long _total;
    private long _slow;
    private long _failed;
    private double _sumMs;
    private double _maxMs;

    public void RecordCommand(double durationMs, bool succeeded, bool isSlow)
    {
        lock (_lock)
        {
            _total++;
            if (!succeeded) _failed++;
            if (isSlow) _slow++;
            _sumMs += Math.Max(0d, durationMs);
            if (durationMs > _maxMs) _maxMs = durationMs;
        }
    }

    public AdminDatabaseDiagnosticsDto GetSnapshot()
    {
        lock (_lock)
        {
            var avg = _total > 0 ? Math.Round(_sumMs / _total, 2) : 0d;
            return new AdminDatabaseDiagnosticsDto(_total, _slow, _failed, avg, Math.Round(_maxMs, 2));
        }
    }
}

/// <summary>
/// Lightweight EF Core command interceptor recording query latencies and flagging slow SQL queries
/// without ever logging SQL parameter values or connection credentials.
/// </summary>
public sealed class ObservabilityDbCommandInterceptor : DbCommandInterceptor
{
    private readonly IDatabaseDiagnosticsTracker _tracker;
    private readonly IOptionsMonitor<ObservabilityOptions> _options;
    private readonly ILogger<ObservabilityDbCommandInterceptor> _logger;

    public ObservabilityDbCommandInterceptor(
        IDatabaseDiagnosticsTracker tracker,
        IOptionsMonitor<ObservabilityOptions> options,
        ILogger<ObservabilityDbCommandInterceptor> logger)
    {
        _tracker = tracker;
        _options = options;
        _logger = logger;
    }

    public override DbDataReader ReaderExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: true);
        return base.ReaderExecuted(command, eventData, result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: true);
        return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override int NonQueryExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: true);
        return base.NonQueryExecuted(command, eventData, result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: true);
        return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override object? ScalarExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: true);
        return base.ScalarExecuted(command, eventData, result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result,
        CancellationToken cancellationToken = default)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: true);
        return base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: false, eventData.Exception);
        base.CommandFailed(command, eventData);
    }

    public override Task CommandFailedAsync(
        DbCommand command,
        CommandErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        RecordExecution(command, eventData.Duration.TotalMilliseconds, succeeded: false, eventData.Exception);
        return base.CommandFailedAsync(command, eventData, cancellationToken);
    }

    private void RecordExecution(DbCommand command, double durationMs, bool succeeded, Exception? exception = null)
    {
        var thresholdMs = Math.Max(10d, _options.CurrentValue.SlowQueryThresholdMs);
        var isSlow = durationMs >= thresholdMs;
        _tracker.RecordCommand(durationMs, succeeded, isSlow);

        if (!succeeded)
        {
            _logger.LogWarning(
                "Database command ({CommandType}) failed after {DurationMs:0.0} ms: {ErrorSummary}",
                command.CommandType,
                durationMs,
                DiagnosticSanitizer.SanitizeException(exception, 250) ?? "Database execution failure");
        }
        else if (isSlow)
        {
            _logger.LogWarning(
                "Slow database command ({CommandType}) completed in {DurationMs:0.0} ms (threshold={ThresholdMs:0} ms).",
                command.CommandType,
                durationMs,
                thresholdMs);
        }
    }
}

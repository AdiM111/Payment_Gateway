using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Thread-safe, low-cardinality API HTTP performance telemetry tracker.
/// </summary>
public interface IApiMetricsTracker
{
    void RecordRequest(string method, string routeTemplate, int statusCode, double durationMs, bool isError);

    AdminApiPerformanceDto GetSnapshot();
}

/// <summary>
/// Thread-safe database query latency & failure counter populated from EF Core command interception.
/// Never stores raw SQL parameters or sensitive query literals.
/// </summary>
public interface IDatabaseDiagnosticsTracker
{
    void RecordCommand(double durationMs, bool succeeded, bool isSlow);

    AdminDatabaseDiagnosticsDto GetSnapshot();
}

/// <summary>
/// Bounded thread-safe store of sanitized recent application log entries for local Admin troubleshooting.
/// </summary>
public interface IApplicationLogStore
{
    void Add(AdminApplicationLogEntryDto entry);

    PagedResult<AdminApplicationLogEntryDto> Query(AdminListApplicationLogsQuery query);

    (int RecentErrors, int RecentWarnings) CountRecentSeverities(DateTimeOffset sinceUtc);
}

/// <summary>
/// Aggregated Admin observability service combining detailed dependency checks, API performance,
/// database diagnostics, worker job metrics, and paginated application logs.
/// </summary>
public interface IAdminObservabilityService
{
    Task<AdminObservabilitySummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default);

    Task<AdminDetailedHealthDto> GetDetailedHealthAsync(CancellationToken cancellationToken = default);

    Task<PagedResult<AdminApplicationLogEntryDto>> ListApplicationLogsAsync(
        AdminListApplicationLogsQuery query,
        CancellationToken cancellationToken = default);
}

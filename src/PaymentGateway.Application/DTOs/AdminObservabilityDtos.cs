namespace PaymentGateway.Application.DTOs;

public sealed record AdminListApplicationLogsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Level = null,
    string? Search = null,
    string? CorrelationId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortDirection = null);

public sealed record AdminApplicationLogEntryDto(
    string Id,
    DateTimeOffset TimestampUtc,
    string Level,
    string Application,
    string Environment,
    string? CorrelationId,
    string Category,
    string Message,
    string? ExceptionSummary);

public sealed record AdminStatusDistributionDto(
    long Status2xx,
    long Status3xx,
    long Status4xx,
    long Status5xx);

public sealed record AdminEndpointPerformanceDto(
    string Method,
    string RouteTemplate,
    long RequestCount,
    long ErrorCount,
    long SlowRequestCount,
    double AvgDurationMs,
    double P95DurationMs,
    double MaxDurationMs);

public sealed record AdminApiPerformanceDto(
    DateTimeOffset CollectedSinceUtc,
    double SlowRequestThresholdMs,
    long TotalRequests,
    long ErrorCount,
    long SlowRequestCount,
    double AvgDurationMs,
    double P95DurationMs,
    double MaxDurationMs,
    AdminStatusDistributionDto StatusDistribution,
    IReadOnlyCollection<AdminEndpointPerformanceDto> Endpoints);

public sealed record AdminDependencyHealthItemDto(
    string Name,
    string Status,
    double DurationMs,
    string Description);

public sealed record AdminDetailedHealthDto(
    string OverallStatus,
    DateTimeOffset CheckedAtUtc,
    string Application,
    string Environment,
    IReadOnlyCollection<AdminDependencyHealthItemDto> Dependencies);

public sealed record AdminWebhookDeliveryStatusSummaryDto(
    long Pending,
    long Retrying,
    long Succeeded,
    long FailedOrDeadLettered,
    long TotalRetries);

public sealed record AdminProviderWebhookSummaryDto(
    long TotalReceived,
    long Processed,
    long Duplicate,
    long InvalidSignature,
    long Failed);

public sealed record AdminOutboxStatusSummaryDto(
    long Pending,
    long Processing,
    long Processed,
    long Failed,
    long TotalRetries,
    DateTimeOffset? OldestPendingAtUtc);

public sealed record AdminDatabaseDiagnosticsDto(
    long TotalQueriesRecorded,
    long SlowQueriesCount,
    long FailedQueriesCount,
    double AvgQueryDurationMs,
    double MaxQueryDurationMs);

public sealed record AdminObservabilitySummaryDto(
    DateTimeOffset GeneratedAtUtc,
    AdminDetailedHealthDto Health,
    AdminApiPerformanceDto ApiPerformance,
    AdminDatabaseDiagnosticsDto DatabaseDiagnostics,
    AdminOutboxStatusSummaryDto Outbox,
    AdminWebhookDeliveryStatusSummaryDto WebhookDeliveries,
    AdminProviderWebhookSummaryDto ProviderWebhooks,
    IReadOnlyCollection<AdminWorkerHealthDto> Workers,
    int RecentErrorCount,
    int RecentWarningCount);

namespace PaymentGateway.Application.DTOs;

public sealed record AdminListAuditLogsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? ActorType = null,
    string? Action = null,
    string? ResourceType = null,
    string? Outcome = null,
    string? MerchantPublicId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortDirection = null);

public sealed record AdminAuditLogSummaryDto(
    Guid Id,
    string? MerchantPublicId,
    string? MerchantName,
    string Actor,
    string ActorType,
    string Action,
    string ResourceType,
    string ResourceId,
    string Outcome,
    string? CorrelationId,
    DateTimeOffset TimestampUtc);

public sealed record AdminAuditLogDetailsDto(
    Guid Id,
    string? MerchantPublicId,
    string? MerchantName,
    string Actor,
    string ActorType,
    string Action,
    string ResourceType,
    string ResourceId,
    string Outcome,
    string? CorrelationId,
    DateTimeOffset TimestampUtc,
    string? DetailsSummary);

public sealed record AdminListOutboxQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Status = null,
    string? EventType = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortDirection = null);

public sealed record AdminOutboxSummaryDto(
    Guid Id,
    string AggregateType,
    Guid AggregateId,
    string EventType,
    string Status,
    int RetryCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ProcessedAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    DateTimeOffset? LockedUntilUtc,
    string? CorrelationId,
    string? ErrorSummary);

public sealed record AdminOutboxDeliveryLinkDto(
    Guid DeliveryId,
    string EndpointPublicId,
    string EventType,
    string Status,
    int AttemptCount,
    int? LastResponseStatusCode,
    DateTimeOffset? NextAttemptAtUtc);

public sealed record AdminOutboxDetailsDto(
    Guid Id,
    string AggregateType,
    Guid AggregateId,
    string EventType,
    string Status,
    int RetryCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ProcessedAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    DateTimeOffset? LockedUntilUtc,
    string? CorrelationId,
    string? ErrorSummary,
    string? SanitizedPayloadSummary,
    IReadOnlyCollection<AdminOutboxDeliveryLinkDto> Deliveries);

public sealed record AdminListReconciliationQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? Provider = null,
    string? Result = null,
    string? MerchantPublicId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? SortDirection = null);

public sealed record AdminReconciliationSummaryDto(
    string ReconciliationId,
    string RecordType,
    string Provider,
    string? MerchantPublicId,
    string? MerchantName,
    string? PaymentReference,
    string? ProviderReference,
    string InternalStatus,
    string? ProviderStatus,
    string ReconciliationResult,
    bool HasMismatch,
    string? DifferenceSummary,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastEvaluatedAtUtc);

public sealed record AdminReconciliationAttemptDto(
    int AttemptNumber,
    string Operation,
    string Status,
    string Provider,
    string? ProviderReference,
    string? FailureCode,
    string? FailureMessage,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc);

public sealed record AdminReconciliationDetailsDto(
    string ReconciliationId,
    string RecordType,
    string Provider,
    string? MerchantPublicId,
    string? MerchantName,
    string? PaymentReference,
    string? ProviderReference,
    string InternalStatus,
    string? ProviderStatus,
    string ReconciliationResult,
    bool HasMismatch,
    string? DifferenceSummary,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastEvaluatedAtUtc,
    long? AmountMinorUnits,
    string? Currency,
    IReadOnlyCollection<AdminReconciliationAttemptDto> RecentAttempts,
    IReadOnlyCollection<AdminAuditLogSummaryDto> AuditHistory);

public sealed record AdminWorkerHealthDto(
    string WorkerName,
    string CurrentStatus,
    bool IsHeartbeatLive,
    string StatusNote,
    int? PollIntervalSeconds,
    DateTimeOffset? LastExecutionAtUtc,
    DateTimeOffset? LastSucceededAtUtc,
    DateTimeOffset? LastFailedAtUtc,
    string? LastErrorSummary,
    int? LastBatchProcessedCount,
    long PendingWorkload,
    long FailedWorkload,
    long ProcessedCount,
    DateTimeOffset? OldestPendingAtUtc,
    long SuccessfulCycles = 0,
    long FailedCycles = 0,
    long? LastCycleDurationMs = null,
    double? AvgCycleDurationMs = null);

public sealed record AdminWorkersHealthResponseDto(
    DateTimeOffset CheckedAtUtc,
    IReadOnlyCollection<AdminWorkerHealthDto> Workers);

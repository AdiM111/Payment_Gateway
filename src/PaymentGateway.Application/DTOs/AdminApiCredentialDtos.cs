namespace PaymentGateway.Application.DTOs;

public sealed record AdminListApiCredentialsQuery(
    int PageSize = 25,
    string? Cursor = null,
    string? Search = null,
    string? MerchantPublicId = null,
    string? Environment = null,
    string? Status = null,
    string? SortDirection = null);

public sealed record AdminApiCredentialSummaryDto(
    string PublicId,
    string MerchantPublicId,
    string MerchantName,
    string Name,
    string KeyPrefix,
    string MaskedKey,
    string Environment,
    IReadOnlyCollection<string> Scopes,
    string Status,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

public sealed record AdminCredentialAuditEventDto(
    string Action,
    string Outcome,
    string Actor,
    string? CorrelationId,
    DateTimeOffset OccurredAtUtc,
    string? Details);

public sealed record AdminApiCredentialDetailsDto(
    string PublicId,
    string MerchantPublicId,
    string MerchantName,
    string MerchantStatus,
    string Name,
    string KeyPrefix,
    string MaskedKey,
    string Environment,
    IReadOnlyCollection<string> Scopes,
    string Status,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset? LastUsedAtUtc,
    IReadOnlyCollection<AdminCredentialAuditEventDto> AuditEvents);

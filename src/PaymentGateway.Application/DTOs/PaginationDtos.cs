namespace PaymentGateway.Application.DTOs;

/// <summary>
/// Standard cursor/page metadata for paginated API queries.
/// </summary>
public sealed record PageRequest(int PageSize = 25, string? Cursor = null);

/// <summary>
/// Standard paginated response envelope.
/// </summary>
public sealed record PagedResult<T>(
    IReadOnlyCollection<T> Items,
    int PageSize,
    string? NextCursor,
    bool HasMore);

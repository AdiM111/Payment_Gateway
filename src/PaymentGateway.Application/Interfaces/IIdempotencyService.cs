namespace PaymentGateway.Application.Interfaces;

public enum IdempotencyClaimOutcome
{
    Claimed = 0,
    ReplayCompleted = 1,
    PayloadMismatch = 2,
    InProgress = 3,
    FailedPreviously = 4
}

public sealed record IdempotencyClaimResult(
    IdempotencyClaimOutcome Outcome,
    Guid RecordId,
    int? StoredStatusCode,
    string? StoredResponseBody,
    string? StoredResourceId);

public interface IIdempotencyService
{
    string ComputeScopedKeyHash(Guid merchantId, string operation, string rawIdempotencyKey);

    string ComputeRequestHash(string operation, object canonicalPayload);

    Task<IdempotencyClaimResult> ClaimAsync(
        Guid merchantId,
        string operation,
        string rawIdempotencyKey,
        string requestHash,
        CancellationToken cancellationToken = default);

    Task CompleteAsync(
        Guid recordId,
        int statusCode,
        string? resourceId,
        string responseBody,
        CancellationToken cancellationToken = default);

    Task StageCompletionAsync(
        Guid recordId,
        int statusCode,
        string? resourceId,
        string responseBody,
        CancellationToken cancellationToken = default);

    Task FailAsync(
        Guid recordId,
        int statusCode,
        string responseBody,
        CancellationToken cancellationToken = default);

    Task<int> PruneExpiredAsync(
        int batchSize = 500,
        CancellationToken cancellationToken = default);
}

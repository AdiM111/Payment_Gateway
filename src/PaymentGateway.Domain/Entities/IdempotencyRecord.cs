using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Tracks merchant request idempotency keys, request payload hashes, and stored replay metadata.
/// </summary>
public sealed class IdempotencyRecord : BaseEntity<Guid>
{
    public Guid MerchantId { get; private set; }

    public string Operation { get; private set; } = string.Empty;

    public string KeyHash { get; private set; } = string.Empty;

    public string RequestHash { get; private set; } = string.Empty;

    public IdempotencyStatus Status { get; private set; }

    public int? ResponseStatusCode { get; private set; }

    public string? ResponseResourceId { get; private set; }

    public string? ResponseBody { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    private IdempotencyRecord()
    {
    }

    private IdempotencyRecord(
        Guid id,
        Guid merchantId,
        string operation,
        string keyHash,
        string requestHash,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        Id = id;
        MerchantId = merchantId;
        Operation = operation;
        KeyHash = keyHash;
        RequestHash = requestHash;
        Status = IdempotencyStatus.InProgress;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public static IdempotencyRecord Create(
        Guid merchantId,
        string operation,
        string keyHash,
        string requestHash,
        DateTimeOffset utcNow,
        DateTimeOffset expiresAtUtc)
    {
        if (merchantId == Guid.Empty)
        {
            throw new DomainException("invalid_merchant_id", "MerchantId is required.");
        }

        if (string.IsNullOrWhiteSpace(operation))
        {
            throw new DomainException("invalid_operation", "Operation name is required.");
        }

        if (string.IsNullOrWhiteSpace(keyHash))
        {
            throw new DomainException("invalid_idempotency_key_hash", "Idempotency key hash is required.");
        }

        if (string.IsNullOrWhiteSpace(requestHash))
        {
            throw new DomainException("invalid_request_hash", "Request hash is required.");
        }

        if (expiresAtUtc <= utcNow)
        {
            throw new DomainException("invalid_expiry", "Idempotency record expiry must be in the future.");
        }

        return new IdempotencyRecord(
            Guid.NewGuid(),
            merchantId,
            operation.Trim(),
            keyHash.Trim(),
            requestHash.Trim(),
            utcNow,
            expiresAtUtc);
    }

    public bool MatchesRequestHash(string requestHash) =>
        string.Equals(RequestHash, requestHash, StringComparison.Ordinal);

    public void MarkCompleted(int statusCode, string? resourceId, string? responseBody, DateTimeOffset utcNow)
    {
        Status = IdempotencyStatus.Completed;
        ResponseStatusCode = statusCode;
        ResponseResourceId = resourceId;
        ResponseBody = responseBody;
        CompletedAtUtc = utcNow;
    }

    public void MarkFailed(int statusCode, string? responseBody, DateTimeOffset utcNow)
    {
        Status = IdempotencyStatus.Failed;
        ResponseStatusCode = statusCode;
        ResponseBody = responseBody;
        CompletedAtUtc = utcNow;
    }
}

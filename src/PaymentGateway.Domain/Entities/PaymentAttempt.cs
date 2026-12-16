using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Records a single provider execution attempt for a payment operation.
/// </summary>
public sealed class PaymentAttempt : BaseEntity<Guid>
{
    public string PublicId { get; private set; } = string.Empty;

    public Guid PaymentId { get; private set; }

    public int AttemptNumber { get; private set; }

    public PaymentOperationType Operation { get; private set; }

    public PaymentAttemptStatus Status { get; private set; }

    public string Provider { get; private set; } = string.Empty;

    public string? ProviderReference { get; private set; }

    public string ProviderIdempotencyKey { get; private set; } = string.Empty;

    public string? FailureCode { get; private set; }

    public string? FailureMessage { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    private PaymentAttempt()
    {
    }

    private PaymentAttempt(
        Guid id,
        string publicId,
        Guid paymentId,
        int attemptNumber,
        PaymentOperationType operation,
        string provider,
        string providerIdempotencyKey,
        DateTimeOffset startedAtUtc)
    {
        Id = id;
        PublicId = publicId;
        PaymentId = paymentId;
        AttemptNumber = attemptNumber;
        Operation = operation;
        Status = PaymentAttemptStatus.Initiated;
        Provider = provider;
        ProviderIdempotencyKey = providerIdempotencyKey;
        StartedAtUtc = startedAtUtc;
    }

    public static PaymentAttempt Initiate(
        Guid paymentId,
        int attemptNumber,
        PaymentOperationType operation,
        string provider,
        string providerIdempotencyKey,
        DateTimeOffset utcNow)
    {
        if (paymentId == Guid.Empty)
        {
            throw new DomainException("invalid_payment_id", "PaymentId is required.");
        }

        if (attemptNumber < 1)
        {
            throw new DomainException("invalid_attempt_number", "Attempt number must be at least 1.");
        }

        if (string.IsNullOrWhiteSpace(providerIdempotencyKey))
        {
            throw new DomainException("invalid_provider_idempotency_key", "Provider idempotency key is required.");
        }

        return new PaymentAttempt(
            Guid.NewGuid(),
            OpaqueId.Generate("att"),
            paymentId,
            attemptNumber,
            operation,
            provider.Trim().ToLowerInvariant(),
            providerIdempotencyKey.Trim(),
            utcNow);
    }

    public void MarkSucceeded(string? providerReference, DateTimeOffset utcNow)
    {
        Status = PaymentAttemptStatus.Succeeded;
        ProviderReference = string.IsNullOrWhiteSpace(providerReference) ? ProviderReference : providerReference.Trim();
        CompletedAtUtc = utcNow;
    }

    public void MarkFailed(string? failureCode, string? failureMessage, DateTimeOffset utcNow)
    {
        Status = PaymentAttemptStatus.Failed;
        FailureCode = string.IsNullOrWhiteSpace(failureCode) ? null : failureCode.Trim();
        FailureMessage = string.IsNullOrWhiteSpace(failureMessage) ? null : failureMessage.Trim();
        CompletedAtUtc = utcNow;
    }

    public void MarkUnknown(string? failureMessage, DateTimeOffset utcNow)
    {
        Status = PaymentAttemptStatus.Unknown;
        FailureMessage = string.IsNullOrWhiteSpace(failureMessage) ? "Provider outcome unknown." : failureMessage.Trim();
        CompletedAtUtc = utcNow;
    }
}

using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Events;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Separate refund aggregate tracking full or partial refunds against a captured payment.
/// </summary>
public sealed class Refund : AggregateRoot<Guid>
{
    public string PublicId { get; private set; } = string.Empty;

    public Guid PaymentId { get; private set; }

    public Guid MerchantId { get; private set; }

    public Money Amount { get; private set; } = null!;

    public RefundStatus Status { get; private set; }

    public string Provider { get; private set; } = string.Empty;

    public string IdempotencyKey { get; private set; } = string.Empty;

    public string ProviderIdempotencyKey { get; private set; } = string.Empty;

    public string? ProviderReference { get; private set; }

    public string? ProviderStatus { get; private set; }

    public string? MerchantReference { get; private set; }

    public string? Reason { get; private set; }

    public string? MetadataJson { get; private set; }

    public string? FailureCode { get; private set; }

    public string? FailureReason { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    private Refund()
    {
    }

    private Refund(
        Guid id,
        string publicId,
        Guid paymentId,
        Guid merchantId,
        Money amount,
        string provider,
        string idempotencyKey,
        string providerIdempotencyKey,
        string? merchantReference,
        string? reason,
        string? metadataJson,
        DateTimeOffset utcNow)
    {
        Id = id;
        PublicId = publicId;
        PaymentId = paymentId;
        MerchantId = merchantId;
        Amount = amount;
        Provider = provider;
        Status = RefundStatus.Created;
        IdempotencyKey = idempotencyKey;
        ProviderIdempotencyKey = providerIdempotencyKey;
        MerchantReference = merchantReference;
        Reason = reason;
        MetadataJson = metadataJson;
        CreatedAtUtc = utcNow;

        RaiseDomainEvent(new RefundCreatedDomainEvent(
            Id,
            PublicId,
            PaymentId,
            Amount.MinorUnits,
            Amount.Currency.Code));
    }

    public static Refund Create(
        Guid paymentId,
        Guid merchantId,
        Money amount,
        string idempotencyKey,
        DateTimeOffset utcNow,
        string? reason = null,
        string provider = "mock",
        string? merchantReference = null,
        string? metadataJson = null)
    {
        if (paymentId == Guid.Empty)
        {
            throw new DomainException("invalid_payment_id", "PaymentId is required.");
        }

        if (merchantId == Guid.Empty)
        {
            throw new DomainException("invalid_merchant_id", "MerchantId is required.");
        }

        ArgumentNullException.ThrowIfNull(amount);
        if (amount.MinorUnits <= 0)
        {
            throw new DomainException("invalid_refund_amount", "Refund amount must be greater than zero minor units.");
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new DomainException("invalid_idempotency_key", "Refund idempotency key is required.");
        }

        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new DomainException("invalid_provider", "Provider identifier is required.");
        }

        var id = Guid.NewGuid();
        var publicId = OpaqueId.Generate("ref");

        return new Refund(
            id,
            publicId,
            paymentId,
            merchantId,
            amount,
            provider.Trim().ToLowerInvariant(),
            idempotencyKey.Trim(),
            $"{publicId}:refund:1",
            string.IsNullOrWhiteSpace(merchantReference) ? null : merchantReference.Trim(),
            string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            string.IsNullOrWhiteSpace(metadataJson) ? null : metadataJson.Trim(),
            utcNow);
    }

    public void MarkPending(string? providerReference, DateTimeOffset utcNow) =>
        MarkPending(providerReference, null, utcNow);

    public void MarkPending(string? providerReference, string? providerStatus, DateTimeOffset utcNow)
    {
        if (Status is not RefundStatus.Created and not RefundStatus.Processing)
        {
            throw new DomainException(
                "invalid_refund_state_transition",
                $"Cannot move refund from '{Status}' to '{RefundStatus.Pending}'.");
        }

        Status = RefundStatus.Pending;
        ApplyProviderMetadata(providerReference, providerStatus);
        UpdatedAtUtc = utcNow;
    }

    public void MarkProcessing(string? providerReference, string? providerStatus, DateTimeOffset utcNow)
    {
        if (Status is not RefundStatus.Created and not RefundStatus.Pending and not RefundStatus.Processing)
        {
            throw new DomainException(
                "invalid_refund_state_transition",
                $"Cannot move refund from '{Status}' to '{RefundStatus.Processing}'.");
        }

        Status = RefundStatus.Processing;
        ApplyProviderMetadata(providerReference, providerStatus);
        UpdatedAtUtc = utcNow;
    }

    public void MarkSucceeded(string? providerReference, DateTimeOffset utcNow) =>
        MarkSucceeded(providerReference, null, utcNow);

    public void MarkSucceeded(string? providerReference, string? providerStatus, DateTimeOffset utcNow)
    {
        if (Status is not RefundStatus.Created and not RefundStatus.Pending and not RefundStatus.Processing)
        {
            throw new DomainException(
                "invalid_refund_state_transition",
                $"Cannot mark refund in status '{Status}' as succeeded.");
        }

        Status = RefundStatus.Succeeded;
        ApplyProviderMetadata(providerReference, providerStatus);
        CompletedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;

        RaiseDomainEvent(new RefundSucceededDomainEvent(
            Id,
            PaymentId,
            Amount.MinorUnits,
            Amount.Currency.Code));
    }

    public void MarkFailed(string? failureCode, DateTimeOffset utcNow) =>
        MarkFailed(failureCode, null, null, null, utcNow);

    public void MarkFailed(
        string? failureCode,
        string? failureReason,
        string? providerReference,
        string? providerStatus,
        DateTimeOffset utcNow)
    {
        if (Status is not RefundStatus.Created and not RefundStatus.Pending and not RefundStatus.Processing)
        {
            throw new DomainException(
                "invalid_refund_state_transition",
                $"Cannot mark refund in status '{Status}' as failed.");
        }

        Status = RefundStatus.Failed;
        FailureCode = string.IsNullOrWhiteSpace(failureCode) ? null : failureCode.Trim();
        FailureReason = string.IsNullOrWhiteSpace(failureReason) ? null : failureReason.Trim();
        ApplyProviderMetadata(providerReference, providerStatus);
        CompletedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    public void Cancel(DateTimeOffset utcNow)
    {
        if (Status is not RefundStatus.Created)
        {
            throw new DomainException(
                "invalid_refund_state_transition",
                $"Only refunds in '{RefundStatus.Created}' status can be cancelled.");
        }

        Status = RefundStatus.Cancelled;
        CompletedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    private void ApplyProviderMetadata(string? providerReference, string? providerStatus)
    {
        if (!string.IsNullOrWhiteSpace(providerReference))
        {
            ProviderReference = providerReference.Trim();
        }

        if (!string.IsNullOrWhiteSpace(providerStatus))
        {
            ProviderStatus = providerStatus.Trim();
        }
    }
}

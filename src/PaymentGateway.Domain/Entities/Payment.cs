using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Events;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.Rules;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Merchant-facing payment aggregate owning the normalized payment lifecycle and state invariants.
/// </summary>
public sealed class Payment : AggregateRoot<Guid>
{
    private static readonly Dictionary<PaymentStatus, HashSet<PaymentStatus>> AllowedTransitions = new()
    {
        [PaymentStatus.Created] =
        [
            PaymentStatus.RequiresAction,
            PaymentStatus.Processing,
            PaymentStatus.Authorized,
            PaymentStatus.Captured,
            PaymentStatus.Failed,
            PaymentStatus.Cancelled
        ],
        [PaymentStatus.RequiresAction] =
        [
            PaymentStatus.Processing,
            PaymentStatus.Authorized,
            PaymentStatus.Captured,
            PaymentStatus.Failed,
            PaymentStatus.Cancelled
        ],
        [PaymentStatus.Processing] =
        [
            PaymentStatus.RequiresAction,
            PaymentStatus.Authorized,
            PaymentStatus.Captured,
            PaymentStatus.Failed,
            PaymentStatus.Cancelled
        ],
        [PaymentStatus.Authorized] =
        [
            PaymentStatus.Captured,
            PaymentStatus.Cancelled,
            PaymentStatus.Failed
        ],
        [PaymentStatus.Captured] =
        [
            PaymentStatus.PartiallyRefunded,
            PaymentStatus.Refunded
        ],
        [PaymentStatus.PartiallyRefunded] =
        [
            PaymentStatus.PartiallyRefunded,
            PaymentStatus.Refunded
        ],
        [PaymentStatus.Failed] = [],
        [PaymentStatus.Cancelled] = [],
        [PaymentStatus.Refunded] = []
    };

    private readonly List<PaymentAttempt> _attempts = [];
    private readonly List<Refund> _refunds = [];

    public string PublicId { get; private set; } = string.Empty;

    public Guid MerchantId { get; private set; }

    public string? MerchantReference { get; private set; }

    public Money Amount { get; private set; } = null!;

    public long CapturedMinorUnits { get; private set; }

    public long RefundedMinorUnits { get; private set; }

    public PaymentStatus Status { get; private set; }

    public string Provider { get; private set; } = string.Empty;

    public string? ProviderReference { get; private set; }

    public string? ProviderOrderId { get; private set; }

    public string? ProviderStatus { get; private set; }

    public string? FailureCode { get; private set; }

    public string? FailureReason { get; private set; }

    public string? Description { get; private set; }

    public string? ReturnUrl { get; private set; }

    public string? NextActionUrl { get; private set; }

    public string? MetadataJson { get; private set; }

    public DateTimeOffset? AuthorizedAtUtc { get; private set; }

    public DateTimeOffset? CapturedAtUtc { get; private set; }

    public DateTimeOffset? CancelledAtUtc { get; private set; }

    public DateTimeOffset? FailedAtUtc { get; private set; }

    public IReadOnlyCollection<PaymentAttempt> Attempts => _attempts.AsReadOnly();

    public IReadOnlyCollection<Refund> Refunds => _refunds.AsReadOnly();

    public long RemainingRefundableMinorUnits => Math.Max(0, CapturedMinorUnits - RefundedMinorUnits);

    private Payment()
    {
    }

    private Payment(
        Guid id,
        string publicId,
        Guid merchantId,
        Money amount,
        string provider,
        string? merchantReference,
        string? description,
        string? returnUrl,
        string? metadataJson,
        DateTimeOffset utcNow)
    {
        Id = id;
        PublicId = publicId;
        MerchantId = merchantId;
        Amount = amount;
        Provider = provider;
        MerchantReference = merchantReference;
        Description = description;
        ReturnUrl = returnUrl;
        MetadataJson = metadataJson;
        Status = PaymentStatus.Created;
        CapturedMinorUnits = 0;
        RefundedMinorUnits = 0;
        CreatedAtUtc = utcNow;

        RaiseDomainEvent(new PaymentCreatedDomainEvent(
            Id,
            PublicId,
            MerchantId,
            Amount.MinorUnits,
            Amount.Currency.Code));
    }

    public static Payment Create(
        Guid merchantId,
        Money amount,
        string provider,
        DateTimeOffset utcNow,
        string? merchantReference = null,
        string? description = null,
        string? returnUrl = null,
        string? metadataJson = null)
    {
        if (merchantId == Guid.Empty)
        {
            throw new DomainException("invalid_merchant_id", "MerchantId is required.");
        }

        ArgumentNullException.ThrowIfNull(amount);
        if (amount.MinorUnits <= 0)
        {
            throw new DomainException("invalid_payment_amount", "Payment amount must be greater than zero minor units.");
        }

        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new DomainException("invalid_provider", "Provider identifier is required.");
        }

        return new Payment(
            Guid.NewGuid(),
            OpaqueId.Generate("pay"),
            merchantId,
            amount,
            provider.Trim().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(merchantReference) ? null : merchantReference.Trim(),
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            string.IsNullOrWhiteSpace(returnUrl) ? null : returnUrl.Trim(),
            string.IsNullOrWhiteSpace(metadataJson) ? null : metadataJson.Trim(),
            utcNow);
    }

    public PaymentAttempt RecordAttempt(
        PaymentOperationType operation,
        string providerIdempotencyKey,
        DateTimeOffset utcNow)
    {
        var nextAttemptNumber = _attempts.Count + 1;
        var attempt = PaymentAttempt.Initiate(
            Id,
            nextAttemptNumber,
            operation,
            Provider,
            providerIdempotencyKey,
            utcNow);

        _attempts.Add(attempt);
        UpdatedAtUtc = utcNow;
        return attempt;
    }

    public void MarkRequiresAction(
        string? providerReference,
        string? providerStatus,
        DateTimeOffset utcNow,
        string? nextActionUrl = null)
    {
        TransitionTo(PaymentStatus.RequiresAction, utcNow);
        ApplyProviderMetadata(providerReference, providerStatus);
        if (!string.IsNullOrWhiteSpace(nextActionUrl))
        {
            NextActionUrl = nextActionUrl.Trim();
        }
    }

    public void MarkProcessing(string? providerReference, string? providerStatus, DateTimeOffset utcNow)
    {
        TransitionTo(PaymentStatus.Processing, utcNow);
        ApplyProviderMetadata(providerReference, providerStatus);
    }

    public void Authorize(string? providerReference, string? providerStatus, DateTimeOffset utcNow)
    {
        TransitionTo(PaymentStatus.Authorized, utcNow);
        AuthorizedAtUtc ??= utcNow;
        ApplyProviderMetadata(providerReference, providerStatus);
    }

    public void Capture(
        long? captureMinorUnits,
        string? providerReference,
        string? providerStatus,
        DateTimeOffset utcNow)
    {
        var amountToCapture = captureMinorUnits ?? Amount.MinorUnits;
        if (amountToCapture <= 0 || amountToCapture > Amount.MinorUnits)
        {
            throw new DomainException(
                "invalid_capture_amount",
                $"Capture amount ({amountToCapture}) must be between 1 and {Amount.MinorUnits} minor units.");
        }

        TransitionTo(PaymentStatus.Captured, utcNow);
        CapturedMinorUnits = amountToCapture;
        CapturedAtUtc = utcNow;
        ApplyProviderMetadata(providerReference, providerStatus);

        RaiseDomainEvent(new PaymentCapturedDomainEvent(
            Id,
            PublicId,
            CapturedMinorUnits,
            Amount.Currency.Code));
    }

    public void Cancel(string? providerStatus, DateTimeOffset utcNow)
    {
        TransitionTo(PaymentStatus.Cancelled, utcNow);
        CancelledAtUtc = utcNow;
        if (!string.IsNullOrWhiteSpace(providerStatus))
        {
            ProviderStatus = providerStatus.Trim();
        }
    }

    public void Fail(
        string? failureCode,
        string? failureReason,
        string? providerReference,
        string? providerStatus,
        DateTimeOffset utcNow)
    {
        TransitionTo(PaymentStatus.Failed, utcNow);
        FailureCode = string.IsNullOrWhiteSpace(failureCode) ? null : failureCode.Trim();
        FailureReason = string.IsNullOrWhiteSpace(failureReason) ? null : failureReason.Trim();
        FailedAtUtc = utcNow;
        ApplyProviderMetadata(providerReference, providerStatus);
    }

    public Refund CreateRefund(
        Money refundAmount,
        string idempotencyKey,
        DateTimeOffset utcNow,
        string? reason = null,
        long pendingRefundMinorUnits = 0,
        string? merchantReference = null,
        string? metadataJson = null)
    {
        CheckRule(new PaymentMustBeRefundableRule(Status));

        ArgumentNullException.ThrowIfNull(refundAmount);
        if (refundAmount.Currency != Amount.Currency)
        {
            throw new DomainException(
                "refund_currency_mismatch",
                $"Refund currency '{refundAmount.Currency.Code}' does not match payment currency '{Amount.Currency.Code}'.");
        }

        var available = RemainingRefundableMinorUnits - Math.Max(0, pendingRefundMinorUnits);
        CheckRule(new RefundMustNotExceedRefundableBalanceRule(refundAmount.MinorUnits, available));

        var refund = Refund.Create(
            Id,
            MerchantId,
            refundAmount,
            idempotencyKey,
            utcNow,
            reason,
            Provider,
            merchantReference,
            metadataJson);
        _refunds.Add(refund);
        UpdatedAtUtc = utcNow;
        return refund;
    }

    public void ApplySucceededRefund(Refund refund, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(refund);
        if (refund.PaymentId != Id)
        {
            throw new DomainException("refund_payment_mismatch", "Refund does not belong to this payment.");
        }

        if (refund.Amount.Currency != Amount.Currency)
        {
            throw new DomainException("refund_currency_mismatch", "Refund currency does not match payment currency.");
        }

        CheckRule(new PaymentMustBeRefundableRule(Status));
        CheckRule(new RefundMustNotExceedRefundableBalanceRule(refund.Amount.MinorUnits, RemainingRefundableMinorUnits));

        RefundedMinorUnits = checked(RefundedMinorUnits + refund.Amount.MinorUnits);
        var nextStatus = RefundedMinorUnits == CapturedMinorUnits
            ? PaymentStatus.Refunded
            : PaymentStatus.PartiallyRefunded;

        TransitionTo(nextStatus, utcNow);

        RaiseDomainEvent(new PaymentRefundedDomainEvent(
            Id,
            PublicId,
            RefundedMinorUnits,
            Amount.Currency.Code));
    }

    public static bool CanTransition(PaymentStatus from, PaymentStatus to) =>
        AllowedTransitions.TryGetValue(from, out var targets) && targets.Contains(to);

    private void TransitionTo(PaymentStatus targetStatus, DateTimeOffset utcNow)
    {
        if (!CanTransition(Status, targetStatus))
        {
            throw new InvalidPaymentStateTransitionException(Status, targetStatus);
        }

        var previous = Status;
        Status = targetStatus;
        UpdatedAtUtc = utcNow;

        RaiseDomainEvent(new PaymentStatusChangedDomainEvent(Id, PublicId, previous, targetStatus));
    }

    public void AssignProviderOrderId(string? providerOrderId)
    {
        if (string.IsNullOrWhiteSpace(providerOrderId))
        {
            return;
        }

        var trimmed = providerOrderId.Trim();
        if (!string.IsNullOrWhiteSpace(ProviderOrderId) &&
            !string.Equals(ProviderOrderId, trimmed, StringComparison.Ordinal))
        {
            throw new DomainException(
                "provider_order_mismatch",
                "Payment is already bound to a different provider order identifier.");
        }

        ProviderOrderId = trimmed;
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

using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Domain.Events;

public sealed record PaymentCreatedDomainEvent(
    Guid PaymentId,
    string PublicId,
    Guid MerchantId,
    long AmountMinorUnits,
    string CurrencyCode) : DomainEvent;

public sealed record PaymentStatusChangedDomainEvent(
    Guid PaymentId,
    string PublicId,
    PaymentStatus PreviousStatus,
    PaymentStatus NewStatus) : DomainEvent;

public sealed record PaymentCapturedDomainEvent(
    Guid PaymentId,
    string PublicId,
    long CapturedMinorUnits,
    string CurrencyCode) : DomainEvent;

public sealed record PaymentRefundedDomainEvent(
    Guid PaymentId,
    string PublicId,
    long RefundedMinorUnits,
    string CurrencyCode) : DomainEvent;

public sealed record RefundCreatedDomainEvent(
    Guid RefundId,
    string PublicId,
    Guid PaymentId,
    long AmountMinorUnits,
    string CurrencyCode) : DomainEvent;

public sealed record RefundSucceededDomainEvent(
    Guid RefundId,
    Guid PaymentId,
    long AmountMinorUnits,
    string CurrencyCode) : DomainEvent;

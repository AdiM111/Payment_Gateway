using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Domain.Exceptions;

/// <summary>
/// Exception raised when an illegal payment lifecycle state transition is attempted.
/// </summary>
public sealed class InvalidPaymentStateTransitionException : DomainException
{
    public PaymentStatus FromStatus { get; }

    public PaymentStatus ToStatus { get; }

    public InvalidPaymentStateTransitionException(PaymentStatus fromStatus, PaymentStatus toStatus)
        : base(
            "invalid_payment_state_transition",
            $"Payment transition from '{fromStatus}' to '{toStatus}' is not allowed.")
    {
        FromStatus = fromStatus;
        ToStatus = toStatus;
    }
}

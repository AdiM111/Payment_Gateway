namespace PaymentGateway.Domain.Rules;

/// <summary>
/// Represents an invariant or business rule enforced by the domain model.
/// </summary>
public interface IBusinessRule
{
    string Code { get; }

    string Message { get; }

    bool IsBroken();
}

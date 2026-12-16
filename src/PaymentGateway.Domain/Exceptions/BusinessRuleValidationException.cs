using PaymentGateway.Domain.Rules;

namespace PaymentGateway.Domain.Exceptions;

/// <summary>
/// Exception raised when a domain <see cref="IBusinessRule"/> invariant is violated.
/// </summary>
public sealed class BusinessRuleValidationException : DomainException
{
    public IBusinessRule BrokenRule { get; }

    public BusinessRuleValidationException(IBusinessRule brokenRule)
        : base(brokenRule.Code, brokenRule.Message)
    {
        BrokenRule = brokenRule;
    }
}

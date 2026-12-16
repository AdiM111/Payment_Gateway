namespace PaymentGateway.Domain.Exceptions;

/// <summary>
/// Base exception for domain invariant and lifecycle violations.
/// </summary>
public class DomainException : Exception
{
    public string Code { get; }

    public DomainException(string code, string message)
        : base(message)
    {
        Code = string.IsNullOrWhiteSpace(code) ? "domain_error" : code;
    }

    public DomainException(string code, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = string.IsNullOrWhiteSpace(code) ? "domain_error" : code;
    }
}

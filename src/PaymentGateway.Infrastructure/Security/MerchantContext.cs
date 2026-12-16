using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Scoped holder populated by merchant API key authentication for tenant-isolated queries.
/// </summary>
public sealed class MerchantContext : IMerchantContext
{
    private IReadOnlyCollection<string> _scopes = [];

    public bool IsAuthenticated { get; private set; }

    public Guid? MerchantId { get; private set; }

    public string? MerchantPublicId { get; private set; }

    public string? CredentialPublicId { get; private set; }

    public IReadOnlyCollection<string> Scopes => _scopes;

    public bool HasScope(string scope) =>
        IsAuthenticated &&
        !string.IsNullOrWhiteSpace(scope) &&
        _scopes.Contains(scope.Trim(), StringComparer.Ordinal);

    public void SetAuthenticated(
        Guid merchantId,
        string merchantPublicId,
        string credentialPublicId,
        IReadOnlyCollection<string> scopes)
    {
        IsAuthenticated = true;
        MerchantId = merchantId;
        MerchantPublicId = merchantPublicId;
        CredentialPublicId = credentialPublicId;
        _scopes = scopes.ToArray();
    }
}

using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Entities;

/// <summary>
/// Merchant tenant aggregate storing configuration, lifecycle status, and allowed currencies.
/// </summary>
public sealed class Merchant : AggregateRoot<Guid>
{
    private readonly List<string> _allowedCurrencies = [];
    private readonly List<string> _allowedReturnDomains = [];
    private readonly List<ApiCredential> _apiCredentials = [];
    private readonly List<Payment> _payments = [];
    private readonly List<IdempotencyRecord> _idempotencyRecords = [];
    private readonly List<MerchantWebhookEndpoint> _webhookEndpoints = [];

    public string PublicId { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public MerchantStatus Status { get; private set; }

    public string? DefaultProvider { get; private set; }

    public long? MaxPaymentAmountMinorUnits { get; private set; }

    public string? ContactPerson { get; private set; }

    public string? Email { get; private set; }

    public string? Phone { get; private set; }

    public string? BusinessAddress { get; private set; }

    public string? BusinessType { get; private set; }

    public IReadOnlyCollection<string> AllowedCurrencies => _allowedCurrencies.AsReadOnly();

    public IReadOnlyCollection<string> AllowedReturnDomains => _allowedReturnDomains.AsReadOnly();

    public IReadOnlyCollection<ApiCredential> ApiCredentials => _apiCredentials.AsReadOnly();

    public IReadOnlyCollection<Payment> Payments => _payments.AsReadOnly();

    public IReadOnlyCollection<IdempotencyRecord> IdempotencyRecords => _idempotencyRecords.AsReadOnly();

    public IReadOnlyCollection<MerchantWebhookEndpoint> WebhookEndpoints => _webhookEndpoints.AsReadOnly();

    private Merchant()
    {
    }

    private Merchant(
        Guid id,
        string publicId,
        string name,
        IEnumerable<Currency> allowedCurrencies,
        string? defaultProvider,
        string? contactPerson,
        string? email,
        string? phone,
        string? businessAddress,
        string? businessType,
        DateTimeOffset utcNow)
    {
        Id = id;
        PublicId = publicId;
        Name = name;
        Status = MerchantStatus.Active;
        DefaultProvider = defaultProvider;
        ApplyBusinessProfile(contactPerson, email, phone, businessAddress, businessType);
        CreatedAtUtc = utcNow;
        _allowedCurrencies.AddRange(allowedCurrencies.Select(c => c.Code).Distinct(StringComparer.Ordinal));
    }

    public static Merchant Create(
        string name,
        IEnumerable<Currency> allowedCurrencies,
        DateTimeOffset utcNow,
        string? defaultProvider = null,
        string? contactPerson = null,
        string? email = null,
        string? phone = null,
        string? businessAddress = null,
        string? businessType = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("invalid_merchant_name", "Merchant name is required.");
        }

        var currencies = allowedCurrencies?.ToList() ?? [];
        if (currencies.Count == 0)
        {
            throw new DomainException("missing_allowed_currencies", "Merchant must allow at least one currency.");
        }

        return new Merchant(
            Guid.NewGuid(),
            OpaqueId.Generate("mrc"),
            name.Trim(),
            currencies,
            string.IsNullOrWhiteSpace(defaultProvider) ? null : defaultProvider.Trim(),
            contactPerson,
            email,
            phone,
            businessAddress,
            businessType,
            utcNow);
    }

    public bool AllowsCurrency(string currencyCode) =>
        _allowedCurrencies.Contains(currencyCode, StringComparer.OrdinalIgnoreCase);

    public void AllowCurrency(Currency currency, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (!_allowedCurrencies.Contains(currency.Code, StringComparer.Ordinal))
        {
            _allowedCurrencies.Add(currency.Code);
            UpdatedAtUtc = utcNow;
        }
    }

    public void UpdateDetails(
        string name,
        IEnumerable<Currency> allowedCurrencies,
        string? defaultProvider,
        DateTimeOffset utcNow)
    {
        if (Status == MerchantStatus.Closed)
        {
            throw new DomainException("merchant_closed", "Closed merchants cannot be updated.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("invalid_merchant_name", "Merchant name is required.");
        }

        var currencies = allowedCurrencies?.ToList() ?? [];
        if (currencies.Count == 0)
            throw new DomainException("missing_allowed_currencies", "Merchant must allow at least one currency.");

        Name = name.Trim();
        DefaultProvider = string.IsNullOrWhiteSpace(defaultProvider) ? null : defaultProvider.Trim();
        _allowedCurrencies.Clear();
        _allowedCurrencies.AddRange(currencies.Select(c => c.Code).Distinct(StringComparer.Ordinal));
        UpdatedAtUtc = utcNow;
    }

    public void UpdateBusinessProfile(
        string? contactPerson,
        string? email,
        string? phone,
        string? businessAddress,
        string? businessType,
        DateTimeOffset utcNow)
    {
        if (Status == MerchantStatus.Closed)
        {
            throw new DomainException("merchant_closed", "Closed merchants cannot be updated.");
        }

        ApplyBusinessProfile(contactPerson, email, phone, businessAddress, businessType);
        UpdatedAtUtc = utcNow;
    }

    private void ApplyBusinessProfile(
        string? contactPerson,
        string? email,
        string? phone,
        string? businessAddress,
        string? businessType)
    {
        ContactPerson = NormalizeOptional(contactPerson);
        Email = NormalizeOptional(email)?.ToLowerInvariant();
        Phone = NormalizeOptional(phone);
        BusinessAddress = NormalizeOptional(businessAddress);
        BusinessType = NormalizeOptional(businessType);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public void UpdatePaymentPolicies(
        long? maxPaymentAmountMinorUnits,
        IEnumerable<string>? allowedReturnDomains,
        DateTimeOffset utcNow)
    {
        if (maxPaymentAmountMinorUnits is <= 0)
        {
            throw new DomainException(
                "invalid_payment_limit",
                "Merchant maximum payment amount must be positive when configured.");
        }

        MaxPaymentAmountMinorUnits = maxPaymentAmountMinorUnits;
        _allowedReturnDomains.Clear();

        if (allowedReturnDomains is not null)
        {
            _allowedReturnDomains.AddRange(allowedReturnDomains
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => d.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal));
        }

        UpdatedAtUtc = utcNow;
    }

    public bool IsReturnDomainAllowed(string host)
    {
        if (_allowedReturnDomains.Count == 0)
        {
            return true;
        }

        var normalized = host.Trim().ToLowerInvariant();
        return _allowedReturnDomains.Any(allowed =>
            string.Equals(normalized, allowed, StringComparison.Ordinal) ||
            normalized.EndsWith($".{allowed}", StringComparison.Ordinal));
    }

    public void Suspend(DateTimeOffset utcNow)
    {
        if (Status == MerchantStatus.Closed)
        {
            throw new DomainException("merchant_closed", "Closed merchants cannot be suspended.");
        }

        Status = MerchantStatus.Suspended;
        UpdatedAtUtc = utcNow;
    }

    public void Activate(DateTimeOffset utcNow)
    {
        if (Status == MerchantStatus.Closed)
        {
            throw new DomainException("merchant_closed", "Closed merchants cannot be reactivated.");
        }

        Status = MerchantStatus.Active;
        UpdatedAtUtc = utcNow;
    }

    public void Close(DateTimeOffset utcNow)
    {
        Status = MerchantStatus.Closed;
        UpdatedAtUtc = utcNow;
    }

    public ApiCredential IssueCredential(
        string name,
        string keyPrefix,
        string keyHash,
        string scopes,
        DateTimeOffset utcNow,
        DateTimeOffset? expiresAtUtc = null)
    {
        if (Status != MerchantStatus.Active)
        {
            throw new DomainException("merchant_not_active", "Only active merchants can issue API credentials.");
        }

        var credential = ApiCredential.Create(Id, name, keyPrefix, keyHash, scopes, utcNow, expiresAtUtc);
        _apiCredentials.Add(credential);
        return credential;
    }
}

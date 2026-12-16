namespace PaymentGateway.Application.Features.Merchants;

/// <summary>
/// Canonical merchant authorization scopes supported by the Payment Gateway.
/// </summary>
public static class GatewayScopes
{
    public const string PaymentsRead = "payments:read";
    public const string PaymentsWrite = "payments:write";
    public const string RefundsRead = "refunds:read";
    public const string RefundsWrite = "refunds:write";
    public const string WebhooksRead = "webhooks:read";
    public const string WebhooksWrite = "webhooks:write";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        PaymentsRead,
        PaymentsWrite,
        RefundsRead,
        RefundsWrite,
        WebhooksRead,
        WebhooksWrite
    };

    public static bool IsValid(string scope) =>
        !string.IsNullOrWhiteSpace(scope) && All.Contains(scope.Trim());

    public static IReadOnlyCollection<string> Parse(string? rawScopes) =>
        string.IsNullOrWhiteSpace(rawScopes)
            ? []
            : rawScopes
                .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

    public static string Serialize(IEnumerable<string> scopes) =>
        string.Join(' ', scopes.Select(s => s.Trim()).Distinct(StringComparer.Ordinal));
}

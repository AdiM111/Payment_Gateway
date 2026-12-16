namespace PaymentGateway.API.Security;

public sealed class CookieAuthOptions
{
    public const string SectionName = "AuthCookies";

    public string RefreshCookieName { get; set; } = "pg_refresh_token";

    public string CsrfCookieName { get; set; } = "pg_csrf_token";

    public bool ForceSecureCookies { get; set; }
}

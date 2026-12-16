namespace PaymentGateway.API.Security;

public static class AuthConstants
{
    public const string MerchantScheme = "MerchantApiKey";
    public const string AdminScheme = "AdminAuth";
    public const string AdminJwtScheme = "AdminJwt";
    public const string AdminProvisioningScheme = "AdminProvisioning";

    public static class Headers
    {
        public const string AdminKey = "X-Admin-Key";
        public const string Authorization = "Authorization";
        public const string CsrfToken = "X-CSRF-Token";
    }

    public static class Claims
    {
        public const string MerchantId = "merchant_id";
        public const string MerchantPublicId = "merchant_public_id";
        public const string CredentialPublicId = "credential_public_id";
        public const string Scope = "scope";
        public const string TokenType = "token_type";
        public const string Permission = "permission";
    }

    public static class Policies
    {
        public const string AdminOnly = "AdminOnly";
        public const string AdminRead = "AdminRead";
        public const string AdminWrite = "AdminWrite";
        public const string AdminSupport = "AdminSupport";
        public const string AdminSuperAdmin = "AdminSuperAdmin";
        public const string PaymentsRead = "Scope:payments:read";
        public const string PaymentsWrite = "Scope:payments:write";
        public const string RefundsRead = "Scope:refunds:read";
        public const string RefundsWrite = "Scope:refunds:write";
        public const string WebhooksRead = "Scope:webhooks:read";
        public const string WebhooksWrite = "Scope:webhooks:write";
    }
}

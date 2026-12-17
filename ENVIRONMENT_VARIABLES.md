# Environment Variables & Configuration Reference

Never commit real secrets, connection passwords, signing keys, or encryption keys to source control. Use [`.env.example`](.env.example) as the general placeholder template, [`.env.docker.example`](.env.docker.example) for isolated local Docker smoke testing, [`.env.staging.example`](.env.staging.example) + [`PaymentGateway.Frontend/.env.staging.example`](PaymentGateway.Frontend/.env.staging.example) for Local Staging simulation (copying to ignored `.env.staging`), and managed secret stores (Kubernetes Secrets, Azure Key Vault, AWS Secrets Manager) for Production. Keep `DevSeedAdmin__Enabled` disabled (`false`) outside local `Development`.

| Variable / Key | Required In | Description |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` | All | `Development`, `Testing`, `Staging`, or `Production` |
| `ConnectionStrings__Payments` | All | SQL Server connection string (`Encrypt=True;TrustServerCertificate=False;` in Production & TLS Staging) |
| `Jwt__SigningKey` | All (API) | Symmetric HMAC-SHA256 signing key (`>= 32` UTF-8 bytes CSPRNG secret) |
| `Jwt__Issuer` / `Jwt__Audience` | All (API) | Expected JWT issuer (`PaymentGateway.API`) & audience (`PaymentGateway.AdminConsole`) |
| `Jwt__AccessTokenLifetimeMinutes` | Optional | Short-lived access token TTL in minutes (default `15`) |
| `Jwt__RefreshTokenLifetimeDays` | Optional | Refresh token TTL in days (default `7`) |
| `PasswordHashing__Iterations` | Optional | PBKDF2-SHA512 iterations (default `310000`, minimum `100000`) |
| `AuthLockout__MaxFailedAttempts` / `LockoutMinutes` | Optional | Progressive lockout threshold (`5`) and lockout window (`15`) |
| `AuthCookies__ForceSecureCookies` | Staging/Prod | Forces `Secure` cookies; `ProductionConfigValidator` requires `true` in Production (and `AuthController` enforces `Secure=true` outside `Development`/`Testing`) |
| `Security__MerchantCredentialPepper` | Staging/Prod | Server-side pepper applied to merchant API key PBKDF2-SHA512 hashes |
| `Security__WebhookSecretEncryptionKey` | Staging/Prod (API + Worker) | Base64-encoded 32-byte (`256`-bit) AES-256-GCM key for encrypting webhook signing secrets |
| `Security__MfaEncryptionKey` | Staging/Prod | Base64-encoded 32-byte (`256`-bit) AES-256-GCM key for encrypting Admin TOTP MFA secrets |
| `Email__Provider` | Staging/Prod | Transactional email transport (`DevelopmentLog` or `SendGrid`; `SendGrid` default in Staging/Prod) |
| `Email__SenderEmail` | When SendGrid enabled | Verified sender email address for password reset & security notifications |
| `Email__SenderName` | Optional | Display sender name (`Payment Gateway Security`) |
| `Email__PublicBaseUrl` | Staging/Prod (SendGrid) | Valid `https://` frontend origin used to build reset/verification URLs cleanly |
| `Email__PasswordResetTokenExpiryMinutes` | Optional | Reset token lifetime in minutes (`5`–`120`, default `30` / `20` Prod) |
| `Email__SendGrid__ApiKey` | When SendGrid enabled | SendGrid Mail Send v3 API Bearer key (`SG....`) injected from secret store |
| `Email__SendGrid__BaseUrl` | Optional | SendGrid HTTPS base URL (`https://api.sendgrid.com/v3/`) |
| `Mfa__Issuer` | Optional | TOTP issuer label displayed in authenticator apps (`PaymentGateway`) |
| `Mfa__EnforceStrictAccess` | Staging/Prod | `true` enforces setup-restricted JWT blocking `/api/v1/admin/*` until required roles enroll MFA |
| `Mfa__ChallengeExpiryMinutes` | Optional | Short-lived login MFA challenge window (`1`–`30`, default `5`) |
| `Cors__AllowedOrigins__0` | Staging/Prod | Explicit allowed frontend origins (wildcard `*` and placeholders rejected by `ProductionConfigValidator`) |
| `ReverseProxy__TrustProxyHeaders` | Staging/Prod | Set `true` behind Nginx/load balancer so `ForwardedHeadersMiddleware` trusts `X-Forwarded-For` and `X-Forwarded-Proto` |
| `ReverseProxy__EnableHttpsRedirection` | Optional | Keep `false` behind Nginx TLS termination; set `true` only if Kestrel serves TLS directly |
| `ReverseProxy__ForwardLimit` | Optional | Maximum reverse-proxy hops processed by `ForwardedHeadersOptions` (default `2`) |
| `AdminAuth__Enabled` | Staging/Prod | Keep `false` in normal Staging/Production operation (`true` only temporarily during Staging bootstrap) |
| `AdminAuth__AllowStaticProvisioningKey` | Staging/Prod | Must be `false` in Production (`true` only temporarily during initial Staging bootstrap) |
| `AdminAuth__ProvisioningKeyHash` | Bootstrap Only | Lowercase SHA-256 hex digest of temporary bootstrap `X-Admin-Key` (prefer over plaintext `ProvisioningKey`) |
| `AdminAuth__RequireMfaInProduction` | Staging/Prod | Must remain `true` in Production (`false` allowed only momentarily during Staging initial bootstrap) |
| `Webhooks__Outbound__RequireHttps` | Staging/Prod | Enforces HTTPS-only outbound merchant webhook destinations (`true` default) |
| `Swagger__Enabled` | Staging/Prod | Keep `false` in Staging and Production |
| `Providers__Mock__WebhookSecret` | Dev/Test/Mock Staging | HMAC-SHA256 verification secret for `MockProviderWebhookHandler` |
| `Providers__Razorpay__Enabled` | Optional (Staging/Dev) | Enables Razorpay provider adapter (`false` default until Sandbox keys injected) |
| `Providers__Razorpay__Mode` | When Razorpay enabled | Must remain `Sandbox` in this release (`Live` blocked by `RazorpayConfigValidator`) |
| `Providers__Razorpay__BaseUrl` | When Razorpay enabled | Razorpay REST API base URL (`https://api.razorpay.com/v1/`) |
| `Providers__Razorpay__KeyId` | When Razorpay enabled | Publishable Razorpay Sandbox key ID (`rzp_test_...`; validated at startup) |
| `Providers__Razorpay__KeySecret` | When Razorpay enabled | Razorpay secret key (server-only Basic Auth + Checkout HMAC verification; never exposed) |
| `Providers__Razorpay__WebhookSecret` | When Razorpay enabled | Razorpay dashboard webhook secret (`X-Razorpay-Signature` raw-body HMAC verification) |
| `Providers__Razorpay__TimeoutSeconds` | Optional | HTTP timeout per Razorpay request (`1`–`120`, default `15`) |
| `FRONTEND_PORT` | Docker Compose | Host port mapped to Nginx container `:8080` (`3000` default) |
| `MSSQL_PID` | Docker Compose | SQL Server 2022 edition identifier (`Developer` for local/staging container testing) |
| `VITE_API_BASE_URL` | Frontend | Empty (`""`) behind Nginx reverse proxy or explicit HTTPS API origin |
| `VITE_APP_ENV` | Frontend | Environment tag embedded at Vite build time (`staging`, `production`) |

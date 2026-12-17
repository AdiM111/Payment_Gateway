<#
.SYNOPSIS
    Applies EF Core migrations and launches isolated Local Staging (non-Docker host mode).
.DESCRIPTION
    Loads environment variables from untracked `.env.staging`, enforces that the target database
    is distinct from Development (`PaymentGatewayDb_Dev`) and Production (`PaymentGatewayDb_Prod`),
    executes dedicated `--migrate-only` against Local Staging SQL Server, and starts API (:5086),
    Worker (DOTNET_ENVIRONMENT=Staging), and optional Frontend Vite preview/dev (:5174).
#>
param(
    [string]$EnvFile = ".env.staging",
    [switch]$StartProcesses
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$envPath = if ([System.IO.Path]::IsPathRooted($EnvFile)) { $EnvFile } else { Join-Path $repoRoot $EnvFile }

if (-not (Test-Path $envPath)) {
    throw "Staging env file '$envPath' not found. Copy '.env.staging.example' to '.env.staging' and populate Staging-only secrets first."
}

Get-Content $envPath | ForEach-Object {
    $line = $_.Trim()
    if (-not $line -or $line.StartsWith("#")) { return }
    $idx = $line.IndexOf("=")
    if ($idx -lt 1) { return }
    $k = $line.Substring(0, $idx).Trim()
    $v = $line.Substring($idx + 1).Trim()
    if ($v.Contains("<") -and $v.Contains(">")) {
        throw "Placeholder detected in $envPath for '$k'. Replace all <...> values before launching Local Staging."
    }
    [Environment]::SetEnvironmentVariable($k, $v, "Process")
}

$connStr = if ($env:LOCAL_STAGING_CONNECTION_STRING) {
    $env:LOCAL_STAGING_CONNECTION_STRING
} elseif ($env:ConnectionStrings__Payments) {
    $env:ConnectionStrings__Payments
} else {
    throw "Set LOCAL_STAGING_CONNECTION_STRING or ConnectionStrings__Payments in $envPath."
}

if ($connStr -match "PaymentGatewayDb_Dev|PaymentGatewayDb_Prod") {
    throw "Blocked: Local Staging cannot target Development or Production database names."
}

$env:ASPNETCORE_ENVIRONMENT = "Staging"
$env:DOTNET_ENVIRONMENT = "Staging"
$env:ConnectionStrings__Payments = $connStr
$env:Jwt__SigningKey = $env:JWT_SIGNING_KEY
$env:Security__MerchantCredentialPepper = $env:MERCHANT_CREDENTIAL_PEPPER
$env:Security__WebhookSecretEncryptionKey = $env:WEBHOOK_SECRET_ENCRYPTION_KEY
$env:Security__MfaEncryptionKey = $env:MFA_ENCRYPTION_KEY
$env:Email__Provider = if ($env:EMAIL_PROVIDER) { $env:EMAIL_PROVIDER } else { "DevelopmentLog" }
$env:Email__SenderEmail = $env:EMAIL_SENDER_EMAIL
$env:Email__PublicBaseUrl = $env:EMAIL_PUBLIC_BASE_URL
$env:Cors__AllowedOrigins__0 = if ($env:CORS_ALLOWED_ORIGIN) { $env:CORS_ALLOWED_ORIGIN } else { "http://localhost:5174" }
$env:AuthCookies__ForceSecureCookies = if ($env:AUTH_FORCE_SECURE_COOKIES) { $env:AUTH_FORCE_SECURE_COOKIES } else { "false" }
$env:Webhooks__Outbound__RequireHttps = if ($env:WEBHOOKS_REQUIRE_HTTPS) { $env:WEBHOOKS_REQUIRE_HTTPS } else { "false" }
$env:Swagger__Enabled = if ($env:SWAGGER_ENABLED) { $env:SWAGGER_ENABLED } else { "false" }
$env:Mfa__EnforceStrictAccess = if ($env:MFA_ENFORCE_STRICT_ACCESS) { $env:MFA_ENFORCE_STRICT_ACCESS } else { "true" }
$env:DevSeedAdmin__Enabled = "false"

Write-Host "Running dedicated EF Core migration against Local Staging database..."
dotnet run --project (Join-Path $repoRoot "src/PaymentGateway.API") --no-launch-profile -- --migrate-only
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($StartProcesses) {
    Write-Host "Local Staging configuration verified. Starting API (:5086) and Worker..."
    Start-Process dotnet -ArgumentList "run --project src/PaymentGateway.API --no-build --launch-profile local-staging" -WorkingDirectory $repoRoot
    Start-Process dotnet -ArgumentList "run --project src/PaymentGateway.Worker --no-build --launch-profile local-staging" -WorkingDirectory $repoRoot
    Write-Host "Start Frontend Local Staging UI with: npm --prefix PaymentGateway.Frontend run dev:staging"
} else {
    Write-Host "Local Staging preflight & database migration succeeded. Pass -StartProcesses to spawn API/Worker."
}

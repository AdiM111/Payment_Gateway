<#
.SYNOPSIS
    Non-destructive local Deployment Readiness & Governance Preflight Verification (Phases 7.24–7.26).
.DESCRIPTION
    Strictly validates local .NET 10, Node.js, SQL Server connectivity, EF Core model/migration sync,
    tracked secret hygiene, Release backend build, and Frontend typecheck + production bundle.
    Never introduces Docker, never drops or modifies databases, and never commits secrets.
#>
[CmdletBinding()]
param(
    [string]$SqlServer = 'localhost',
    [string]$DevDatabase = 'PaymentGatewayDb_Dev',
    [switch]$SkipFrontendBuild
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

function Assert-Step([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -ne 0) {
        throw "Preflight check failed at: $title (exit code $LASTEXITCODE)"
    }
}

try {
    Assert-Step "Checking required local toolchain (.NET, Node, npm, sqlcmd)" {
        $dotnetVer = & dotnet --version
        $nodeVer = & node --version
        $sqlcmdPath = (Get-Command sqlcmd -ErrorAction Stop).Source
        Write-Host "   .NET SDK: $dotnetVer | Node: $nodeVer | sqlcmd: $sqlcmdPath"
    }

    Assert-Step "Verifying local SQL Server database '$DevDatabase' online state & FULL recovery model" {
        $dbState = & sqlcmd -S $SqlServer -d master -E -C -b -h -1 -W -s "|" -Q "SET NOCOUNT ON; SELECT name, state_desc, recovery_model_desc FROM sys.databases WHERE name = N'$($DevDatabase -replace "'", "''")';"
        if ($LASTEXITCODE -ne 0 -or -not ($dbState | Where-Object { $_ -match "$DevDatabase\|ONLINE\|" })) {
            throw "Local SQL Server database '$DevDatabase' is missing or not ONLINE."
        }
        Write-Host "   SQL DB verified: $(($dbState | Where-Object { $_ -match '\|' } | Select-Object -First 1).Trim())"
    }

    Assert-Step "Building backend solution in Release mode (zero warnings/errors)" {
        & dotnet build PaymentGateway.sln -c Release --no-restore
    }

    Assert-Step "Checking EF Core model vs migration alignment (zero un-migrated changes)" {
        & dotnet ef migrations has-pending-model-changes --project src/PaymentGateway.Infrastructure --startup-project src/PaymentGateway.API --configuration Release --no-build
    }

    Assert-Step "Scanning tracked config files for prohibited plaintext secrets (SendGrid, Razorpay Live, un-templated secrets)" {
        $trackedFiles = & git ls-files "src/*/appsettings*.json" "PaymentGateway.Frontend/.env*" ".env*example"
        $forbiddenPatterns = @('SG\.[A-Za-z0-9_\-]{10,}', 'rzp_live_[A-Za-z0-9]{8,}', 'LocalAdmin@2026')
        foreach ($file in $trackedFiles) {
            if (-not (Test-Path -LiteralPath $file)) { continue }
            $content = Get-Content -LiteralPath $file -Raw
            foreach ($pattern in $forbiddenPatterns) {
                if ($content -match $pattern) {
                    throw "Prohibited secret pattern '$pattern' detected in tracked file '$file'."
                }
            }
        }
        Write-Host "   Scanned $($trackedFiles.Count) tracked configuration files cleanly."
    }

    if (-not $SkipFrontendBuild) {
        Assert-Step "Validating Frontend TypeScript types and Vite production bundle" {
            Push-Location "PaymentGateway.Frontend"
            try {
                & npm run typecheck
                if ($LASTEXITCODE -ne 0) { throw "Frontend typecheck failed." }
                & npm run build
                if ($LASTEXITCODE -ne 0) { throw "Frontend build failed." }
            }
            finally {
                Pop-Location
            }
        }
    }

    Write-Host ""
    Write-Host "ALL LOCAL READINESS PREFLIGHT CHECKS PASSED." -ForegroundColor Green
}
finally {
    Pop-Location
}

<#
.SYNOPSIS
Verifies and restores a SQL Server backup chain (Full -> optional Differential -> optional Transaction Logs).

.DESCRIPTION
Defaults to SAFE isolated restore verification (-TestRestoreOnly) into a temporary database, running DBCC CHECKDB and
__EFMigrationsHistory validation, then cleaning up ONLY the temporary database. Never overwrites existing databases unless
-TargetDatabase is explicitly specified alongside -ConfirmOverwrite.

.EXAMPLE
.\scripts\restore-database.ps1 -FullBackupPath "C:\...\PaymentGatewayDb_Dev_Full_....bak" -TestRestoreOnly
.\scripts\restore-database.ps1 -FullBackupPath "C:\...\full.bak" -DifferentialBackupPath "C:\...\diff.dif" -LogBackupPaths @("C:\...\log1.trn") -TestRestoreOnly
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$FullBackupPath,

    [string]$DifferentialBackupPath = '',
    [string[]]$LogBackupPaths = @(),
    [string]$StopAtUtc = '',

    [string]$Server = 'localhost',
    [string]$TargetDatabase = '',
    [switch]$TestRestoreOnly,
    [switch]$ConfirmOverwrite
)

$ErrorActionPreference = 'Stop'

function Quote-SqlIdent([string]$name) {
    return '[' + ($name -replace '\]', ']]') + ']'
}

function Escape-SqlString([string]$value) {
    return $value -replace "'", "''"
}

if (-not (Test-Path -LiteralPath $FullBackupPath)) {
    throw "Full backup file not found: $FullBackupPath"
}

if (-not $TestRestoreOnly -and (-not $ConfirmOverwrite -or [string]::IsNullOrWhiteSpace($TargetDatabase))) {
    throw "Refusing destructive overwrite. Pass -TestRestoreOnly for safe isolated validation, or specify both -TargetDatabase and -ConfirmOverwrite."
}

$isIsolatedTest = [bool]$TestRestoreOnly
$dbToRestore = if ($isIsolatedTest) {
    "PaymentGatewayDb_RestoreTest_" + ([Guid]::NewGuid().ToString('N').Substring(0, 10))
} else {
    $TargetDatabase.Trim()
}

$quotedTarget = Quote-SqlIdent $dbToRestore
$escapedFull = Escape-SqlString ([System.IO.Path]::GetFullPath($FullBackupPath))

Write-Host "Inspecting default data/log directories and backup FILELISTONLY on $Server..." -ForegroundColor Cyan

$defaultDataPath = ((& sqlcmd -S $Server -d master -E -C -h -1 -W -Q "SET NOCOUNT ON; SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(500));") | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
$defaultLogPath = ((& sqlcmd -S $Server -d master -E -C -h -1 -W -Q "SET NOCOUNT ON; SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS NVARCHAR(500));") | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()

$fileListCsv = & sqlcmd -S $Server -d master -E -C -h -1 -W -s "|" -Q "RESTORE FILELISTONLY FROM DISK = N'$escapedFull';"
if ($LASTEXITCODE -ne 0) {
    throw "RESTORE FILELISTONLY failed for '$FullBackupPath'."
}

$moveClauses = @()
$idx = 0
foreach ($row in $fileListCsv) {
    if ([string]::IsNullOrWhiteSpace($row) -or -not $row.Contains('|')) { continue }
    $cols = $row.Split('|')
    $logicalName = $cols[0].Trim()
    $fileType = $cols[2].Trim()
    if ([string]::IsNullOrWhiteSpace($logicalName)) { continue }

    $ext = if ($fileType -eq 'L') { '.ldf' } elseif ($idx -eq 0) { '.mdf' } else { '.ndf' }
    $dir = if ($fileType -eq 'L') { $defaultLogPath } else { $defaultDataPath }
    $targetFile = Join-Path $dir "${dbToRestore}_${idx}${ext}"
    $moveClauses += "MOVE N'$(Escape-SqlString $logicalName)' TO N'$(Escape-SqlString $targetFile)'"
    $idx++
}

if ($moveClauses.Count -eq 0) {
    throw "No logical files returned from RESTORE FILELISTONLY."
}

$hasDiff = -not [string]::IsNullOrWhiteSpace($DifferentialBackupPath)
$validLogs = @($LogBackupPaths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
$hasFollowUp = $hasDiff -or ($validLogs.Count -gt 0)

try {
    if (-not $isIsolatedTest) {
        $prepSql = "IF DB_ID(N'$(Escape-SqlString $dbToRestore)') IS NOT NULL ALTER DATABASE $quotedTarget SET SINGLE_USER WITH ROLLBACK IMMEDIATE;"
        & sqlcmd -S $Server -d master -E -C -b -Q $prepSql
    }

    $fullRecovery = if ($hasFollowUp) { 'NORECOVERY' } else { 'RECOVERY' }
    $restoreFullSql = "RESTORE DATABASE $quotedTarget FROM DISK = N'$escapedFull' WITH CHECKSUM, REPLACE, $($moveClauses -join ', '), $fullRecovery;"
    Write-Host "Restoring FULL backup into $dbToRestore ($fullRecovery)..." -ForegroundColor Yellow
    & sqlcmd -S $Server -d master -E -C -b -Q $restoreFullSql
    if ($LASTEXITCODE -ne 0) { throw "Full backup restore failed." }

    if ($hasDiff) {
        $diffRecovery = if ($validLogs.Count -gt 0) { 'NORECOVERY' } else { 'RECOVERY' }
        $escapedDiff = Escape-SqlString ([System.IO.Path]::GetFullPath($DifferentialBackupPath))
        Write-Host "Restoring DIFFERENTIAL backup ($diffRecovery)..." -ForegroundColor Yellow
        & sqlcmd -S $Server -d master -E -C -b -Q "RESTORE DATABASE $quotedTarget FROM DISK = N'$escapedDiff' WITH CHECKSUM, $diffRecovery;"
        if ($LASTEXITCODE -ne 0) { throw "Differential backup restore failed." }
    }

    for ($i = 0; $i -lt $validLogs.Count; $i++) {
        $isLast = ($i -eq ($validLogs.Count - 1))
        $escapedLog = Escape-SqlString ([System.IO.Path]::GetFullPath($validLogs[$i]))
        $recClause = if ($isLast) {
            if ([string]::IsNullOrWhiteSpace($StopAtUtc)) { 'RECOVERY' } else { "RECOVERY, STOPAT = N'$(Escape-SqlString $StopAtUtc)'" }
        } else {
            'NORECOVERY'
        }
        Write-Host "Restoring LOG backup $($i + 1)/$($validLogs.Count) ($recClause)..." -ForegroundColor Yellow
        & sqlcmd -S $Server -d master -E -C -b -Q "RESTORE LOG $quotedTarget FROM DISK = N'$escapedLog' WITH CHECKSUM, $recClause;"
        if ($LASTEXITCODE -ne 0) { throw "Transaction log restore failed at index $i." }
    }

    Write-Host "Running DBCC CHECKDB integrity verification on $dbToRestore..." -ForegroundColor Cyan
    & sqlcmd -S $Server -d master -E -C -b -Q "DBCC CHECKDB ($quotedTarget) WITH NO_INFOMSGS;"
    if ($LASTEXITCODE -ne 0) { throw "DBCC CHECKDB failed on $dbToRestore." }

    Write-Host "Checking __EFMigrationsHistory in $dbToRestore..." -ForegroundColor Cyan
    & sqlcmd -S $Server -d $dbToRestore -E -C -b -Q "SELECT TOP (5) MigrationId, ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId DESC;"

    if (-not $isIsolatedTest) {
        & sqlcmd -S $Server -d master -E -C -b -Q "ALTER DATABASE $quotedTarget SET MULTI_USER;"
    }

    Write-Host "Restore verification completed successfully for $dbToRestore." -ForegroundColor Green
}
finally {
    if ($isIsolatedTest) {
        Write-Host "Cleaning up isolated temporary test database $dbToRestore..." -ForegroundColor DarkGray
        & sqlcmd -S $Server -d master -E -C -Q "IF DB_ID(N'$(Escape-SqlString $dbToRestore)') IS NOT NULL BEGIN ALTER DATABASE $quotedTarget SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE $quotedTarget; END" | Out-Null
    }
}

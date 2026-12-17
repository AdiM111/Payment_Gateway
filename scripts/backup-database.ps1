<#
.SYNOPSIS
Creates and verifies a native SQL Server backup (Full, Differential, or TransactionLog) for the Payment Gateway database.

.DESCRIPTION
Connects to local SQL Server via Integrated Security or explicit parameters without storing credentials in source control.
Queries SERVERPROPERTY('InstanceDefaultBackupPath') when -BackupDirectory is omitted, checks recovery model before log backups,
creates a unique UTC timestamped backup with CHECKSUM (and COMPRESSION when supported), and runs RESTORE VERIFYONLY.

.EXAMPLE
.\scripts\backup-database.ps1 -BackupType Full
.\scripts\backup-database.ps1 -BackupType Differential
.\scripts\backup-database.ps1 -BackupType TransactionLog
#>
[CmdletBinding()]
param(
    [ValidateSet('Full', 'Differential', 'TransactionLog')]
    [string]$BackupType = 'Full',

    [string]$Server = 'localhost',
    [string]$Database = 'PaymentGatewayDb_Dev',
    [string]$BackupDirectory = '',
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'

function Quote-SqlIdent([string]$name) {
    return '[' + ($name -replace '\]', ']]') + ']'
}

function Invoke-SqlScalar([string]$query, [string]$dbName = $Database) {
    $escaped = $query -replace '"', '\"'
    $output = & sqlcmd -S $Server -d $dbName -E -C -h -1 -W -Q $escaped
    if ($LASTEXITCODE -ne 0) {
        throw "sqlcmd failed on '$dbName'."
    }
    $lines = $output | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    return ($lines | Select-Object -First 1).Trim()
}

Write-Host "Inspecting SQL Server capabilities on $Server ($Database)..." -ForegroundColor Cyan

$edition = Invoke-SqlScalar "SET NOCOUNT ON; SELECT CAST(SERVERPROPERTY('Edition') AS NVARCHAR(200));" 'master'
$defaultBackupPath = Invoke-SqlScalar "SET NOCOUNT ON; SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS NVARCHAR(500));" 'master'
$recoveryModel = Invoke-SqlScalar "SET NOCOUNT ON; SELECT recovery_model_desc FROM sys.databases WHERE name = N'$($Database -replace "'", "''")';" 'master'

if ([string]::IsNullOrWhiteSpace($recoveryModel)) {
    throw "Database '$Database' was not found on server '$Server'."
}

if ($BackupType -eq 'TransactionLog' -and $recoveryModel -notin @('FULL', 'BULK_LOGGED')) {
    throw "TransactionLog backup requires FULL or BULK_LOGGED recovery model. '$Database' currently uses '$recoveryModel'."
}

$targetDir = if ([string]::IsNullOrWhiteSpace($BackupDirectory)) { $defaultBackupPath } else { [System.IO.Path]::GetFullPath($BackupDirectory) }
$escapedDir = $targetDir -replace "'", "''"
$dirExistsOnSql = Invoke-SqlScalar "SET NOCOUNT ON; DECLARE @r TABLE (F INT, D INT, P INT); INSERT INTO @r EXEC master.dbo.xp_fileexist N'$escapedDir'; SELECT D FROM @r;" 'master'
if ($dirExistsOnSql -ne '1' -and -not (Test-Path -LiteralPath $targetDir)) {
    New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
}

$ext = switch ($BackupType) {
    'Full' { 'bak' }
    'Differential' { 'dif' }
    'TransactionLog' { 'trn' }
}

$timestamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfffZ')
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$safeDb = ($Database -replace '[^a-zA-Z0-9_\-]', '_')
$filePath = Join-Path $targetDir "${safeDb}_${BackupType}_${timestamp}_${suffix}.${ext}"

$supportsCompression = -not ($edition -match 'Express')
$withOptions = @()
if ($BackupType -eq 'Differential') { $withOptions += 'DIFFERENTIAL' }
$withOptions += 'CHECKSUM'
if ($supportsCompression) { $withOptions += 'COMPRESSION' }
$withOptions += 'INIT'
$withOptions += "NAME = N'${safeDb}-${BackupType}-${timestamp}'"
$withOptions += 'STATS = 10'

$verb = if ($BackupType -eq 'TransactionLog') { 'BACKUP LOG' } else { 'BACKUP DATABASE' }
$quotedDb = Quote-SqlIdent $Database
$escapedPath = $filePath -replace "'", "''"
$backupSql = "$verb $quotedDb TO DISK = N'$escapedPath' WITH $($withOptions -join ', ');"

Write-Host "Running $BackupType backup -> $filePath" -ForegroundColor Yellow
& sqlcmd -S $Server -d master -E -C -b -Q $backupSql
if ($LASTEXITCODE -ne 0) {
    throw "Backup command failed for '$Database'."
}

if (-not $SkipVerify) {
    Write-Host "Verifying backup checksum (RESTORE VERIFYONLY)..." -ForegroundColor Cyan
    & sqlcmd -S $Server -d master -E -C -b -Q "RESTORE VERIFYONLY FROM DISK = N'$escapedPath' WITH CHECKSUM;"
    if ($LASTEXITCODE -ne 0) {
        throw "RESTORE VERIFYONLY failed for '$filePath'."
    }
}

$fileSize = if (Test-Path -LiteralPath $filePath) {
    (Get-Item -LiteralPath $filePath).Length
} else {
    Invoke-SqlScalar "SET NOCOUNT ON; SELECT TOP (1) CAST(ISNULL(compressed_backup_size, backup_size) AS BIGINT) FROM msdb.dbo.backupset WHERE database_name = N'$($Database -replace "'", "''")' ORDER BY backup_finish_date DESC, backup_set_id DESC;" 'master'
}
Write-Host "Backup completed cleanly. RecoveryModel=$recoveryModel Compressed=$supportsCompression SizeBytes=$fileSize Path=$filePath" -ForegroundColor Green

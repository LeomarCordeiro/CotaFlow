param(
    [Parameter(Mandatory=$true)][ValidatePattern('^cotaflow_(dev|test)(_[a-z0-9_]+)?$')][string]$Database,
    [string]$DbHost = "127.0.0.1",
    [int]$Port = 0,
    [string]$Username = "cotaflow_lab"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
foreach ($migration in @("0001_initial.sql", "0002_proposal_audit.sql", "0003_idempotency.sql", "0004_proposal_outbox.sql", "0005_outbox_delivery.sql", "0006_proposal_attachments.sql")) {
    $file = Join-Path $root "migrations/$migration"
    & "$PSScriptRoot/invoke-psql.ps1" $Database $DbHost $Port $Username @('-f',$file)
    if ($LASTEXITCODE -ne 0) { throw "Migration $migration falhou (psql exit code $LASTEXITCODE)." }
}
Write-Host "MIGRATION OK: $Database -> version 6" -ForegroundColor Green

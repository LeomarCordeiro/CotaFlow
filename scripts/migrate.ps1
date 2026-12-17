param(
    [Parameter(Mandatory=$true)][ValidatePattern('^cotaflow_(dev|test)(_[a-z0-9_]+)?$')][string]$Database,
    [string]$DbHost = "127.0.0.1",
    [int]$Port = 0,
    [string]$Username = "cotaflow_lab"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$migrations = Get-ChildItem -LiteralPath (Join-Path $root 'migrations') -Filter '*.sql' |
    Where-Object Name -Match '^\d{4}_' | Sort-Object Name
foreach ($migration in $migrations) {
    & "$PSScriptRoot/invoke-psql.ps1" $Database $DbHost $Port $Username @('-f',$migration.FullName)
    if ($LASTEXITCODE -ne 0) { throw "Migration $($migration.Name) falhou (psql exit code $LASTEXITCODE)." }
}
Write-Host "MIGRATION OK: $Database -> version 7" -ForegroundColor Green

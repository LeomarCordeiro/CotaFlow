param(
    [ValidatePattern('^cotaflow_(dev|test|perf)(_[a-z0-9_]+)?$')][string]$Database="cotaflow_dev",
    [string]$DbHost="127.0.0.1", [int]$Port=0,
    [string]$Username="cotaflow_lab",
    [ValidateRange(1000,100000)][int]$Rows=20000
)
$ErrorActionPreference="Stop"
$root=Split-Path -Parent $PSScriptRoot
$dir=Join-Path $root ".local"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$out=Join-Path $dir ("postgres-plans-$Rows-" + (Get-Date -Format yyyyMMdd-HHmmss) + ".txt")
$file=Join-Path $PSScriptRoot "sql/benchmark-postgres.sql"
& "$PSScriptRoot/invoke-psql.ps1" $Database $DbHost $Port $Username @('-v',"rows=$Rows",'-o',$out,'-f',$file)
if ($LASTEXITCODE -ne 0) { throw "Benchmark falhou (psql exit $LASTEXITCODE). Consulte saída parcial: $out" }
if (-not (Test-Path $out) -or -not (Select-String -Path $out -Pattern 'FINISHED / no persistent' -Quiet)) {
    throw "Relatório incompleto: $out"
}
Write-Host "EXPLAIN LAB OK: $out" -ForegroundColor Green

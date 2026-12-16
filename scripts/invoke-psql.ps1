param($Database, $DbHost, $Port, $Username, [string[]]$SqlArgs)
$root = Split-Path $PSScriptRoot
$data = "$root/.local/pg18"
$localLab = $DbHost -eq '127.0.0.1' -and (Test-Path "$data/PG_VERSION")
if (!$Port) { $Port = if ($localLab) { 55432 } else { 5432 } }
$psql = "$env:ProgramFiles\PostgreSQL\18\bin\psql.exe"
if (!(Test-Path $psql)) { $psql = (Get-Command psql -CommandType Application -ErrorAction Stop).Source }
$previous = $env:PGPASSWORD
try {
    if ($localLab -and $Port -eq 55432) {
        $ctl = Join-Path (Split-Path $psql) 'pg_ctl.exe'
        & $ctl -D $data status | Out-Null
        if ($LASTEXITCODE -eq 3) { & $ctl -D $data -l "$root/.local/pg.log" -w start }
        if ($LASTEXITCODE) { throw 'PostgreSQL local indisponivel' }
        if ($Username -eq 'cotaflow_lab' -and $Database -in @('cotaflow_dev','cotaflow_test')) {
            $secret = Get-Content "$root/.local/lab.key" | ConvertTo-SecureString
            $env:PGPASSWORD = [Net.NetworkCredential]::new('', $secret).Password
        }
    }
    & $psql -X -h $DbHost -p $Port -U $Username -d $Database -v ON_ERROR_STOP=1 @SqlArgs
    if ($LASTEXITCODE) { throw "psql exit $LASTEXITCODE" }
} finally { $env:PGPASSWORD = $previous }

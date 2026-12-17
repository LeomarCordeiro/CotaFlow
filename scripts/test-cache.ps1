# Run with a separate PowerShell process and Docker Desktop.
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$postgres = "cotaflow-cache-db-$suffix"
$redis = "cotaflow-cache-redis-$suffix"
$database = 'cotaflow_test_cache'
$env:POSTGRES_PASSWORD = [Guid]::NewGuid().ToString('N')
$dotnet = Join-Path $PWD '.tools/dotnet/dotnet.exe'
if (!(Test-Path $dotnet)) { $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source }

function Invoke-LabDocker {
    docker @args
    if ($LASTEXITCODE) { throw "Docker falhou (exit $LASTEXITCODE)." }
}

function Read-LabPort([string]$Container, [int]$ContainerPort) {
    $binding = Invoke-LabDocker port $Container "$ContainerPort/tcp"
    if ($binding -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Porta de laboratório fora do loopback.' }
    $Matches[1]
}

try {
    $mount = "type=bind,src=$(Join-Path $PWD 'migrations'),dst=/migrations,readonly"
    Invoke-LabDocker run --detach --name $postgres -p '127.0.0.1::5432' -e "POSTGRES_DB=$database" -e POSTGRES_USER=cotaflow_lab -e POSTGRES_PASSWORD --mount $mount postgres:18 | Out-Null
    Invoke-LabDocker run --detach --name $redis -p '127.0.0.1::6379' redis:8.4-alpine | Out-Null
    $databasePort = Read-LabPort $postgres 5432
    $redisPort = Read-LabPort $redis 6379
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        docker exec $postgres pg_isready -h 127.0.0.1 -U cotaflow_lab -d $database | Out-Null
        if (!$LASTEXITCODE -and (docker exec $redis redis-cli ping) -eq 'PONG') { break }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'PostgreSQL ou Redis não ficou disponível.' }
        Start-Sleep -Seconds 1
    } while ($true)
    $migrations = Get-ChildItem migrations -Filter '*.sql' | Where-Object Name -Match '^\d{4}_' | Sort-Object Name
    foreach ($pass in 1..2) {
        foreach ($migration in $migrations) {
            Invoke-LabDocker exec $postgres psql -X -v ON_ERROR_STOP=1 -U cotaflow_lab -d $database -f "/migrations/$($migration.Name)" | Out-Null
        }
        Write-Host "Migrações do laboratório aplicadas. Passagem $pass."
    }
    $env:COTAFLOW_TEST_DATABASE_URL = "Host=127.0.0.1;Port=$databasePort;Database=$database;Username=cotaflow_lab;Password=$env:POSTGRES_PASSWORD"
    $env:COTAFLOW_TEST_REDIS = "127.0.0.1:$redisPort"
    & $dotnet test tests/CotaFlow.CacheTests -c Release --artifacts-path .local/cache-tests --nologo
    if ($LASTEXITCODE) { throw 'Falha na integração de cache Redis.' }
} finally {
    foreach ($container in $redis,$postgres) {
        if (docker ps -a --filter "name=^$container$" --format '{{.Names}}') { docker rm --force --volumes $container | Out-Null }
    }
    Remove-Item Env:POSTGRES_PASSWORD,Env:COTAFLOW_TEST_REDIS,Env:COTAFLOW_TEST_DATABASE_URL -ErrorAction SilentlyContinue
}

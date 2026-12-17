# Run in a separate PowerShell process. All broker and database resources are disposable.
param([switch]$IncludePostgres)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$broker = "cotaflow-sns-sqs-$suffix"
$postgres = "cotaflow-messaging-db-$suffix"
$database = 'cotaflow_test_messaging'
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
    Invoke-LabDocker run --detach --name $broker -p '127.0.0.1::4566' -e 'SERVICES=sns,sqs,s3' -e SQS_ENDPOINT_STRATEGY=dynamic -e DISABLE_EVENTS=1 localstack/localstack:4.14.0 | Out-Null
    $migrationMount = "type=bind,src=$(Join-Path $PWD 'migrations'),dst=/migrations,readonly"
    Invoke-LabDocker run --detach --name $postgres -p '127.0.0.1::5432' -e "POSTGRES_DB=$database" -e POSTGRES_USER=cotaflow_lab -e POSTGRES_PASSWORD --mount $migrationMount postgres:18 | Out-Null
    $brokerPort = Read-LabPort $broker 4566
    $databasePort = Read-LabPort $postgres 5432
    $env:COTAFLOW_LOCALSTACK_URL = "http://127.0.0.1:$brokerPort"
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        try {
            $health = Invoke-RestMethod "$env:COTAFLOW_LOCALSTACK_URL/_localstack/health" -TimeoutSec 2
            if ($health.services.sns -in 'available','running' -and $health.services.sqs -in 'available','running' -and
                $health.services.s3 -in 'available','running') {
                docker exec $postgres pg_isready -h 127.0.0.1 -U cotaflow_lab -d $database | Out-Null
                if (!$LASTEXITCODE) { break }
            }
        } catch { }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'LocalStack ou PostgreSQL não ficou disponível.' }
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
    if ($IncludePostgres) {
        & $dotnet test tests/CotaFlow.PostgresTests -c Release --artifacts-path .local/messaging-postgres --nologo
        if ($LASTEXITCODE) { throw 'Falha nos testes de entrega PostgreSQL.' }
    }
    & $dotnet test tests/CotaFlow.MessagingTests -c Release --artifacts-path .local/messaging-aws --nologo
    if ($LASTEXITCODE) { throw 'Falha nos testes SNS/SQS ou S3 em LocalStack.' }
} finally {
    foreach ($container in $broker,$postgres) {
        if (docker ps -a --filter "name=^$container$" --format '{{.Names}}') { docker rm --force --volumes $container | Out-Null }
    }
    Remove-Item Env:POSTGRES_PASSWORD,Env:COTAFLOW_LOCALSTACK_URL,Env:COTAFLOW_TEST_DATABASE_URL -ErrorAction SilentlyContinue
}

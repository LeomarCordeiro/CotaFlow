# Run in a separate PowerShell process with Docker Desktop. The project and database are disposable.
param(
    [ValidateRange(1024,65535)][int]$Port = 16260,
    [ValidateRange(1000,200000)][int]$Rows = 50000,
    [ValidateRange(1,64)][int]$Workers = 16,
    [ValidateRange(1,5000)][int]$OperationsPerWorker = 360,
    [ValidateRange(1,8)][int]$Rounds = 3
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$project = "cotaflow-load-$([Guid]::NewGuid().ToString('N').Substring(0,12))"
$composeFiles = @('-f', 'compose.yaml', '-f', 'compose.cache.yaml')
$env:COTAFLOW_API_PORT = "$Port"
$env:COTAFLOW_API_IMAGE = "${project}-api:local"
$env:COTAFLOW_CATALOG_IMAGE = "${project}-catalog:local"
$env:COTAFLOW_DB_PASSWORD = [Guid]::NewGuid().ToString('N')
$env:COTAFLOW_OUTBOX_ENABLED = 'false'
$env:COTAFLOW_ATTACHMENTS_ENABLED = 'false'
$env:COTAFLOW_PROPOSAL_CACHE_ENABLED = 'false'
$env:COTAFLOW_PROPOSAL_CACHE_TTL_SECONDS = '600'
Remove-Item Env:COTAFLOW_LOAD_TOKEN -ErrorAction SilentlyContinue
$url = "http://127.0.0.1:$Port"
$node = (Get-Command node -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$dotnet = Join-Path $PWD '.tools/dotnet/dotnet.exe'
if (!(Test-Path $dotnet)) { $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }
$artifacts = Join-Path $PWD '.local'
[void](New-Item -Path $artifacts -ItemType Directory -Force)
$reportPath = Join-Path $artifacts "$project.json"
$report = [ordered]@{
    dateUtc = [DateTime]::UtcNow.ToString('o')
    node = & $node --version
    docker = docker version --format '{{.Server.Version}}'
    host = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
    hostLogicalProcessors = [Environment]::ProcessorCount
    rows = $Rows
    workers = $Workers
    operationsPerWorker = $OperationsPerWorker
    warmupRequests = 480
    rounds = @()
    comparison = [ordered]@{}
    resilience = [ordered]@{}
    passed = $false
}

function Invoke-LoadCompose {
    docker compose -p $project @composeFiles @args
    if ($LASTEXITCODE) { throw "Docker Compose falhou (exit $LASTEXITCODE)." }
}

function Invoke-Load([string]$Mode, [int]$Count = $OperationsPerWorker) {
    $output = & $node scripts/load-proposals.mjs $Mode $Port $Workers $Count $Rows
    $code = $LASTEXITCODE
    if ($code) { throw "Cenário $Mode falhou (exit $code). $output" }
    $output | ConvertFrom-Json -AsHashtable
}

function Read-RedisStats {
    $stats = @{}
    Invoke-LoadCompose exec -T redis redis-cli INFO stats | ForEach-Object {
        if ($_ -match '^(keyspace_hits|keyspace_misses):(\d+)\s*$') { $stats[$Matches[1]] = [long]$Matches[2] }
    }
    if ($stats.Count -ne 2) { throw 'Contadores do Redis indisponíveis.' }
    $stats
}

function Wait-Ready {
    $until = [DateTime]::UtcNow.AddSeconds(45)
    do {
        try {
            $response = Invoke-WebRequest "$url/health/ready" -SkipHttpErrorCheck -TimeoutSec 5
            if ($response.StatusCode -eq 200) { return }
        } catch { }
        Start-Sleep -Seconds 1
    } while ([DateTime]::UtcNow -lt $until)
    throw 'A API não ficou pronta após restaurar o PostgreSQL.'
}

function Median([object[]]$Values) {
    $ordered = @($Values | Where-Object { $null -ne $_ } | Sort-Object)
    if (!$ordered.Count) { return $null }
    $middle = [int][math]::Floor($ordered.Count / 2)
    if ($ordered.Count % 2) { return $ordered[$middle] }
    ($ordered[$middle - 1] + $ordered[$middle]) / 2
}

try {
    $tool = 'tools/CotaFlow.SecurityTools'
    & $dotnet build $tool -c Release --nologo
    if ($LASTEXITCODE) { throw 'Falha no build da ferramenta de credenciais.' }
    $dll = "$tool/bin/Release/net10.0/CotaFlow.SecurityTools.dll"
    $env:Auth__SigningKeyBase64 = & $dotnet $dll generate-key
    if ($LASTEXITCODE) { throw 'Falha ao gerar chave JWT.' }
    foreach ($role in 'Operator','Reviewer','Auditor') {
        $password = [Guid]::NewGuid().ToString('N')
        $hash = $password | & $dotnet $dll hash-password-stdin
        if ($LASTEXITCODE) { throw "Falha ao gerar hash de $role." }
        Set-Item -Path "Env:Auth__${role}PasswordHash" -Value $hash
        Set-Item -Path "Env:COTAFLOW_LOAD_$($role.ToUpperInvariant())_PASSWORD" -Value $password
    }
    Invoke-LoadCompose up --build --detach --wait --wait-timeout 150
    $health = Invoke-RestMethod "$url/health"
    if ($health.status -ne 'ok' -or $health.storage -ne 'postgres' -or !$health.version) {
        throw 'O teste de carga exige uma API saudável com versão informada e PostgreSQL.'
    }
    $report.apiVersion = $health.version
    $seed = Get-Content scripts/sql/load-fixtures.sql -Raw
    $seed | docker compose -p $project @composeFiles exec -T postgres psql -X -v ON_ERROR_STOP=1 -v "fixture_rows=$Rows" -U cotaflow -d cotaflow_dev
    if ($LASTEXITCODE) { throw 'Falha ao inserir dados sintéticos.' }
    $report.postgres = (Invoke-LoadCompose exec -T postgres psql -XAt -U cotaflow -d cotaflow_dev -c 'SHOW server_version;').Trim()
    $report.redis = (Invoke-LoadCompose exec -T redis redis-server --version).Trim()

    for ($round = 1; $round -le $Rounds; $round++) {
        $order = if ($round % 2) { 'off','on' } else { 'on','off' }
        foreach ($cache in $order) {
            $env:COTAFLOW_PROPOSAL_CACHE_ENABLED = if ($cache -eq 'on') { 'true' } else { 'false' }
            Invoke-LoadCompose up --no-build --force-recreate --no-deps --detach --wait --wait-timeout 60 api
            $before = Read-RedisStats
            $run = Invoke-Load steady
            $after = Read-RedisStats
            $run.round = $round
            $run.cache = $cache
            $run.redisHitsIncludingWarmup = $after.keyspace_hits - $before.keyspace_hits
            $run.redisMissesIncludingWarmup = $after.keyspace_misses - $before.keyspace_misses
            if (($cache -eq 'on' -and $run.redisHitsIncludingWarmup -lt $run.attempted / 2) -or
                ($cache -eq 'off' -and $run.redisHitsIncludingWarmup -ne 0)) {
                throw "Contagem de acertos incompatível com cache $cache."
            }
            $report.rounds += $run
            Write-Host "Rodada $round, Redis $cache, $($run.requestsPerSecond) req/s, p95 $($run.all.p95_ms) ms."
        }
    }
    foreach ($cache in 'off','on') {
        $samples = @($report.rounds | Where-Object cache -eq $cache)
        $report.comparison[$cache] = [ordered]@{
            medianRequestsPerSecond = Median ($samples.requestsPerSecond)
            medianP50ms = Median ($samples | ForEach-Object { $_.all.p50_ms })
            medianP95ms = Median ($samples | ForEach-Object { $_.all.p95_ms })
            medianP99ms = Median ($samples | ForEach-Object { $_.all.p99_ms })
            medianListP95ms = Median ($samples | ForEach-Object { $_.list.p95_ms })
            medianDetailP95ms = Median ($samples | ForEach-Object { $_.detail.p95_ms })
            errors = ($samples.errors | Measure-Object -Sum).Sum
        }
    }

    $env:COTAFLOW_PROPOSAL_CACHE_ENABLED = 'true'
    Invoke-LoadCompose up --no-build --force-recreate --no-deps --detach --wait --wait-timeout 60 api
    $credentials = @{username='operator'; password=$env:COTAFLOW_LOAD_OPERATOR_PASSWORD} | ConvertTo-Json
    $token = (Invoke-RestMethod "$url/api/v1/auth/login" -Method Post -ContentType application/json -Body $credentials).accessToken
    $env:COTAFLOW_LOAD_TOKEN = $token
    $report.resilience.beforeFault = Invoke-Load fallback 10
    Invoke-LoadCompose exec -T redis redis-cli CLIENT PAUSE 5000 ALL | Out-Null
    $report.resilience.redisTimeout = Invoke-Load fallback 4
    if ($report.resilience.redisTimeout.all.p95_ms -lt 250) { throw 'A pausa do Redis não foi observada na amostra.' }
    Invoke-LoadCompose stop redis
    $report.resilience.redisStopped = Invoke-Load fallback 20
    $report.resilience.concurrentWrite = Invoke-Load write
    $env:COTAFLOW_LOAD_PROBE_ID = $report.resilience.concurrentWrite.id
    $state = Invoke-LoadCompose exec -T postgres psql -XAt -U cotaflow -d cotaflow_dev -c @'
SELECT (SELECT count(*) FROM cotaflow.proposals WHERE applicant_code = 'LOAD-RESILIENCE'),
       (SELECT count(*) FROM cotaflow.proposals WHERE applicant_code = 'LOAD-CATALOG-TIMEOUT'),
       (SELECT count(*) FROM cotaflow.proposal_audit a JOIN cotaflow.proposals p ON p.id = a.proposal_id
        WHERE p.applicant_code = 'LOAD-RESILIENCE');
'@
    if ($state -ne '1|0|2') { throw 'Estado inesperado após os testes de escrita concorrente e timeout.' }
    Invoke-LoadCompose start redis
    $redisDeadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if ((docker compose -p $project @composeFiles exec -T redis redis-cli ping 2>$null) -eq 'PONG') {
            $before = Read-RedisStats
            $probe = Invoke-Load probe
            $after = Read-RedisStats
            if ($after.keyspace_hits -gt $before.keyspace_hits) {
                $probe.cacheHit = $true
                $report.resilience.redisRecovered = $probe
                break
            }
        }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $redisDeadline)
    if (!$report.resilience.redisRecovered) { throw 'O Redis voltou, mas a API não retomou o uso do cache.' }

    Invoke-LoadCompose stop postgres
    $ready = Invoke-WebRequest "$url/health/ready" -SkipHttpErrorCheck -TimeoutSec 15
    $unavailable = Invoke-WebRequest "$url/api/v1/proposals/$env:COTAFLOW_LOAD_PROBE_ID" -Headers @{Authorization="Bearer $token"} -SkipHttpErrorCheck -TimeoutSec 30
    if ($ready.StatusCode -ne 503 -or $unavailable.StatusCode -ne 503) {
        throw "PostgreSQL indisponível retornou readiness $($ready.StatusCode) e consulta $($unavailable.StatusCode)."
    }
    $report.resilience.postgresDown = @{readiness = [int]$ready.StatusCode; query = [int]$unavailable.StatusCode}
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Invoke-LoadCompose start postgres
    Wait-Ready
    $report.resilience.postgresRecoverySeconds = [math]::Round($watch.Elapsed.TotalSeconds, 3)
    $report.resilience.postgresRecovered = Invoke-Load probe
    $report.passed = $true
    Write-Host 'LOAD & RESILIENCE OK: Redis lento, Redis parado, catálogo lento, PostgreSQL indisponível e recuperação.'
} finally {
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $reportPath -Encoding utf8
    Write-Host "Relatório: $reportPath"
    Invoke-LoadCompose down --volumes
    foreach ($image in $env:COTAFLOW_API_IMAGE,$env:COTAFLOW_CATALOG_IMAGE) {
        if (docker image ls --filter "reference=$image" --format '{{.ID}}') { docker image rm $image | Out-Null }
    }
}

# Run in a separate PowerShell process. The Compose project and database are disposable.
param(
    [int]$Port = 16190,
    [string]$BrowserChannel,
    [switch]$VerifyMonitoring,
    [switch]$VerifyOutbox,
    [switch]$WithRedis,
    [string]$SourceRoot = (Split-Path $PSScriptRoot),
    [string]$ApiImage,
    [string]$CatalogImage,
    [string]$WebImage
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $SourceRoot
$root = (Get-Location).Path
$project = "cotaflow-release-test-$([Guid]::NewGuid().ToString('N').Substring(0,12))"
$dotnet = Join-Path $root '.tools/dotnet/dotnet.exe'
if (!(Test-Path $dotnet)) {
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
}
$npm = (Get-Command npm.cmd,npm -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$npm) { throw 'Instale o npm antes de executar o teste full stack.' }

$providedImages = @($ApiImage, $CatalogImage, $WebImage | Where-Object { $_ })
if ($providedImages.Count -notin 0,3) { throw 'Informe as três imagens ou nenhuma delas.' }
$useBuiltImages = $providedImages.Count -eq 3
$buildOption = if ($useBuiltImages) { '--no-build' } else { '--build' }
foreach ($image in $providedImages) {
    docker image inspect $image | Out-Null
    if ($LASTEXITCODE) { throw "Imagem de teste indisponível localmente: $image" }
}

if ($VerifyMonitoring -and !$env:COTAFLOW_GRAFANA_PASSWORD) { throw 'Configure a senha do Grafana local.' }
$env:COTAFLOW_STACK_TELEMETRY = if ($VerifyMonitoring) { 'otlp' } else { 'none' }
$env:COTAFLOW_MONITORING_VERIFY = if ($VerifyMonitoring) { '1' } else { '0' }
$env:COTAFLOW_OUTBOX_TRANSPORT = 'postgres'
$env:COTAFLOW_API_IMAGE = if ($useBuiltImages) { $ApiImage } else { "${project}-api:local" }
$env:COTAFLOW_CATALOG_IMAGE = if ($useBuiltImages) { $CatalogImage } else { "${project}-catalog:local" }
$env:COTAFLOW_WEB_IMAGE = if ($useBuiltImages) { $WebImage } else { "${project}-web:local" }
$env:COTAFLOW_DB_PASSWORD = [Guid]::NewGuid().ToString('N')
$env:COTAFLOW_WEB_PORT = "$Port"
$env:COTAFLOW_E2E_URL = "http://127.0.0.1:$Port"
if ($BrowserChannel) { $env:COTAFLOW_E2E_BROWSER = $BrowserChannel }

$tool = 'tools/CotaFlow.SecurityTools'
& $dotnet build $tool -c Release --nologo
if ($LASTEXITCODE) { throw 'Falha no build da ferramenta de credenciais.' }
$dll = "$tool/bin/Release/net10.0/CotaFlow.SecurityTools.dll"
$env:Auth__SigningKeyBase64 = & $dotnet $dll generate-key
if ($LASTEXITCODE) { throw 'Falha ao gerar a chave JWT.' }
foreach ($role in 'Operator','Reviewer','Auditor') {
    $password = [Guid]::NewGuid().ToString('N')
    $hash = $password | & $dotnet $dll hash-password-stdin
    if ($LASTEXITCODE) { throw "Falha ao gerar o hash de $role." }
    Set-Item -Path "Env:Auth__${role}PasswordHash" -Value $hash
    Set-Item -Path "Env:COTAFLOW_E2E_$($role.ToUpperInvariant())_PASSWORD" -Value $password
}

function Invoke-ReleaseCompose {
    docker compose -p $project @composeFiles @args
    if ($LASTEXITCODE) { throw "Docker Compose falhou (exit $LASTEXITCODE)." }
}

$composeFiles = @('-f', 'compose.yaml', '-f', 'compose.fullstack.yaml')
if ($WithRedis) { $composeFiles += @('-f', 'compose.cache.yaml') }

function Read-ReleaseDatabase([string]$Sql) {
    Invoke-ReleaseCompose exec -T postgres psql -X -v ON_ERROR_STOP=1 -U cotaflow -d cotaflow_dev -Atc $Sql
}

function Assert-OutboxDelivered {
    $query = @'
SELECT count(*) FROM cotaflow.proposal_outbox o
JOIN cotaflow.proposal_event_queue q USING (event_id)
JOIN cotaflow.proposal_event_inbox i USING (event_id)
JOIN cotaflow.proposal_event_projection p ON p.proposal_id = o.proposal_id
JOIN cotaflow.proposals original ON original.id = o.proposal_id
WHERE o.published_at IS NOT NULL AND q.consumed_at IS NOT NULL
AND p.proposal_version = 3
AND ((original.applicant_code = 'CAND-E2E-APROVAR' AND p.event_type = 'proposal.approved')
  OR (original.applicant_code = 'CAND-E2E-REJEITAR' AND p.event_type = 'proposal.rejected'))
'@
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if ((Read-ReleaseDatabase $query) -eq '6') { return }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Esperados seis eventos publicados, consumidos e deduplicados, com duas projeções finais.'
}

function Assert-OutboxTelemetry {
    $traceId = Read-ReleaseDatabase @'
SELECT split_part(o.trace_parent, '-', 2)
FROM cotaflow.proposal_outbox o JOIN cotaflow.proposals p ON p.id = o.proposal_id
WHERE p.applicant_code = 'CAND-E2E-APROVAR' AND o.event_type = 'proposal.created'
'@
    if ($traceId -notmatch '^[0-9a-f]{32}$') { throw 'Contexto W3C da criação ausente na outbox.' }
    $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("cotaflow:$env:COTAFLOW_GRAFANA_PASSWORD"))
    $traceUrl = "http://127.0.0.1:13000/api/datasources/proxy/uid/cotaflow-tempo/api/traces/$traceId"
    $promql = [Uri]::EscapeDataString('sum by (stage, outcome) (cotaflow_outbox_deliveries_total{job="cotaflow-api"})')
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $trace = Invoke-RestMethod $traceUrl -Headers @{ Authorization = "Basic $basic" } -SkipHttpErrorCheck -TimeoutSec 3
        $spans = @($trace.batches | ForEach-Object { $_.scopeSpans } | ForEach-Object { $_.spans })
        $producer = $spans | Where-Object name -eq 'outbox.publish' | Select-Object -First 1
        $consumer = $spans | Where-Object name -eq 'outbox.consume' | Select-Object -First 1
        $metrics = Invoke-RestMethod "http://127.0.0.1:19090/api/v1/query?query=$promql" -TimeoutSec 3
        $published = $metrics.data.result | Where-Object { $_.metric.stage -eq 'publish' -and $_.metric.outcome -eq 'published' }
        $consumed = $metrics.data.result | Where-Object { $_.metric.stage -eq 'consume' -and $_.metric.outcome -eq 'consumed' }
        if ($producer.spanId -and $consumer.parentSpanId -eq $producer.spanId -and
            $published -and [double]$published.value[1] -ge 6 -and $consumed -and [double]$consumed.value[1] -ge 6) {
            Write-Host "OUTBOX OTLP OK: Tempo Trace ID $traceId, métricas de publish e consume no Prometheus."
            return
        }
        Start-Sleep -Seconds 1
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Spans encadeados ou métricas da outbox ausentes após exportação OTLP.'
}

$url = $env:COTAFLOW_E2E_URL
try {
    Invoke-ReleaseCompose config --quiet
    Invoke-ReleaseCompose up $buildOption --detach --wait --wait-timeout 150
    if ((Invoke-RestMethod "$url/health").storage -ne 'postgres') { throw 'A API deve usar PostgreSQL.' }

    Push-Location frontend
    try {
        & $npm exec -- playwright test
        if ($LASTEXITCODE) { throw 'A suíte Playwright falhou.' }
    } finally { Pop-Location }
    if ($VerifyOutbox) {
        Assert-OutboxDelivered
        if ($VerifyMonitoring) { Assert-OutboxTelemetry }
    }

    # Recreate every container, keep the named volume and rerun migrations.
    Invoke-ReleaseCompose down
    Invoke-ReleaseCompose up --no-build --detach --wait --wait-timeout 150
    $body = @{username='auditor'; password=$env:COTAFLOW_E2E_AUDITOR_PASSWORD} | ConvertTo-Json
    $token = (Invoke-RestMethod "$url/api/v1/auth/login" -Method Post -ContentType application/json -Body $body).accessToken
    $headers = @{ Authorization = "Bearer $token" }
    foreach ($case in @(
        @{ status = 'Approved'; applicant = 'CAND-E2E-APROVAR' },
        @{ status = 'Rejected'; applicant = 'CAND-E2E-REJEITAR' }
    )) {
        $list = Invoke-RestMethod "$url/api/v1/proposals?status=$($case.status)" -Headers $headers
        $proposal = @($list.items | Where-Object applicantCode -eq $case.applicant)
        if ($proposal.Count -ne 1) { throw "Proposta $($case.status) ausente após recriar a pilha." }
        $history = Invoke-RestMethod "$url/api/v1/proposals/$($proposal[0].id)/audit" -Headers $headers
        if ($history.Count -ne 3 -or $history[-1].action -ne $case.status) {
            throw "Histórico $($case.status) inconsistente após recriar a pilha."
        }
    }
    if ($VerifyOutbox) {
        Assert-OutboxDelivered
        Write-Host 'OUTBOX OK: seis eventos consumidos e duas projeções finais preservadas após recriar os containers.'
    }
    Write-Host 'FULL STACK OK: quatro cenários Playwright, decisões e trilhas persistidas após recriar os containers.'
} catch {
    docker compose -p $project @composeFiles ps --all
    docker compose -p $project @composeFiles logs --tail 35
    throw
} finally {
    Invoke-ReleaseCompose down --volumes
    if (!$useBuiltImages) {
        foreach ($image in $env:COTAFLOW_API_IMAGE,$env:COTAFLOW_CATALOG_IMAGE,$env:COTAFLOW_WEB_IMAGE) {
            if (docker image ls --filter "reference=$image" --format '{{.ID}}') { docker image rm $image | Out-Null }
        }
    }
}

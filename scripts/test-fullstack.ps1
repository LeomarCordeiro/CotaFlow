# Run in a separate PowerShell process. The Compose project and database are disposable.
param(
    [int]$Port = 16190,
    [string]$BrowserChannel,
    [switch]$VerifyMonitoring,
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
    docker compose -p $project -f compose.yaml -f compose.fullstack.yaml @args
    if ($LASTEXITCODE) { throw "Docker Compose falhou (exit $LASTEXITCODE)." }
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
    Write-Host 'FULL STACK OK: quatro cenários Playwright, decisões e trilhas persistidas após recriar os containers.'
} catch {
    docker compose -p $project -f compose.yaml -f compose.fullstack.yaml ps --all
    docker compose -p $project -f compose.yaml -f compose.fullstack.yaml logs --tail 35
    throw
} finally {
    Invoke-ReleaseCompose down --volumes
    if (!$useBuiltImages) {
        foreach ($image in $env:COTAFLOW_API_IMAGE,$env:COTAFLOW_CATALOG_IMAGE,$env:COTAFLOW_WEB_IMAGE) {
            if (docker image ls --filter "reference=$image" --format '{{.ID}}') { docker image rm $image | Out-Null }
        }
    }
}

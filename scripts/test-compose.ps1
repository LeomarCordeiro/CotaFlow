# Run in a separate PowerShell process. Credentials are generated for this run.
param([int]$Port = 15086, [string]$ApiImage, [string]$CatalogImage)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$dotnet = Join-Path $PWD '.tools/dotnet/dotnet.exe'
if (!(Test-Path $dotnet)) {
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
}
$project = "cotaflow-smoke-$([Guid]::NewGuid().ToString('N'))"
$env:COTAFLOW_API_PORT = "$Port"
$env:COTAFLOW_OUTBOX_TRANSPORT = 'postgres'
if ([bool]$ApiImage -ne [bool]$CatalogImage) { throw 'Informe as duas imagens ou nenhuma.' }
$env:COTAFLOW_API_IMAGE = if ($ApiImage) { $ApiImage } else { "${project}-api:local" }
$env:COTAFLOW_CATALOG_IMAGE = if ($CatalogImage) { $CatalogImage } else { "${project}-catalog:local" }
$buildOption = if ($ApiImage) { '--no-build' } else { '--build' }
$env:COTAFLOW_DB_PASSWORD = [Guid]::NewGuid().ToString('N')
$tool = 'tools/CotaFlow.SecurityTools'
& $dotnet build $tool -c Release --nologo
if ($LASTEXITCODE) { throw 'Falha no build da ferramenta de credenciais.' }
$dll = "$tool/bin/Release/net10.0/CotaFlow.SecurityTools.dll"
$env:Auth__SigningKeyBase64 = & $dotnet $dll generate-key
if ($LASTEXITCODE) { throw 'Falha ao gerar chave JWT.' }
$credentials = @{}
foreach ($role in 'Operator', 'Reviewer', 'Auditor') {
    $password = [Guid]::NewGuid().ToString('N')
    $hash = $password | & $dotnet $dll hash-password-stdin
    if ($LASTEXITCODE) { throw "Falha ao gerar hash de $role." }
    Set-Item -Path "Env:Auth__${role}PasswordHash" -Value $hash
    $credentials[$role] = ConvertTo-SecureString $password -AsPlainText -Force
}

function Invoke-Compose {
    docker compose -p $project @args
    if ($LASTEXITCODE) { throw "Docker Compose falhou (exit $LASTEXITCODE)." }
}

$url = "http://127.0.0.1:$Port"
try {
    Invoke-Compose up $buildOption --detach --wait --wait-timeout 120
    $health = Invoke-RestMethod "$url/health"
    if ($health.storage -ne 'postgres') { throw 'Storage inesperado.' }
    & ./scripts/smoke.ps1 -BaseUrl $url -PasswordProvider { param($user) $credentials[$user] }
    # Reapply all migrations and restart the stack while keeping its volume.
    Invoke-Compose down
    Invoke-Compose up --no-build --detach --wait --wait-timeout 120
    $operatorPassword = [Net.NetworkCredential]::new('', $credentials.Operator).Password
    $body = @{username='operator'; password=$operatorPassword} | ConvertTo-Json
    $token = (Invoke-RestMethod "$url/api/v1/auth/login" -Method Post -ContentType application/json -Body $body).accessToken
    $result = Invoke-RestMethod "$url/api/v1/proposals?status=Approved" -Headers @{Authorization="Bearer $token"}
    if ($result.total -ne 1) { throw 'Proposta aprovada ausente após recriar o ambiente.' }
    Write-Host 'COMPOSE SMOKE OK: PostgreSQL, catálogo, migrações reaplicadas e persistência após recriação.'
} catch {
    docker compose -p $project ps --all
    docker compose -p $project logs --tail 40
    throw
} finally {
    Invoke-Compose down --volumes
    if (!$ApiImage) {
        docker image remove $env:COTAFLOW_API_IMAGE $env:COTAFLOW_CATALOG_IMAGE
    }
}

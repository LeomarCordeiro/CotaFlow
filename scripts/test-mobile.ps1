# Run in a separate PowerShell process with the Android emulator already running, or use -Web or -Rest.
param(
    [string]$DeviceId = 'emulator-5554',
    [ValidateSet('10.0.2.2','127.0.0.1')][string]$DeviceHost = '10.0.2.2',
    [ValidateRange(1024,65535)][int]$Port = 16276,
    [ValidateRange(1024,65535)][int]$WebPort = 16277,
    [switch]$Web,
    [switch]$Rest
)
$ErrorActionPreference = 'Stop'
if ($Web -and $Rest) { throw 'Use apenas uma opção de teste.' }
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$root = (Get-Location).Path
$project = "cotaflow-mobile-test-$([Guid]::NewGuid().ToString('N').Substring(0,12))"
$env:COTAFLOW_API_PORT = "$Port"
$env:COTAFLOW_MOBILE_WEB_PORT = "$WebPort"
$env:COTAFLOW_API_IMAGE = "${project}-api:local"
$env:COTAFLOW_CATALOG_IMAGE = "${project}-catalog:local"
$env:COTAFLOW_DB_PASSWORD = [Guid]::NewGuid().ToString('N')
$env:COTAFLOW_OUTBOX_ENABLED = 'false'
$env:COTAFLOW_ATTACHMENTS_ENABLED = 'false'
$env:FLUTTER_SUPPRESS_ANALYTICS = 'true'
$flutter = Join-Path $root '.tools/flutter/bin/flutter.bat'
if (!(Test-Path $flutter)) { $flutter = (Get-Command flutter -ErrorAction Stop | Select-Object -First 1).Source }
$dotnet = Join-Path $root '.tools/dotnet/dotnet.exe'
if (!(Test-Path $dotnet)) { $dotnet = (Get-Command dotnet -ErrorAction Stop | Select-Object -First 1).Source }
$privateDir = Join-Path $root '.local'
[void](New-Item -Path $privateDir -ItemType Directory -Force)
$defines = Join-Path $privateDir "$project.json"
$composeFiles = @('-f','compose.yaml')
if ($Web) {
    if (!(Test-Path -LiteralPath mobile/build/web/index.html)) { throw 'Compile a prévia Flutter com flutter build web.' }
    if (!(Test-Path -LiteralPath frontend/node_modules/playwright/package.json)) { throw 'Instale o Playwright com npm --prefix frontend ci.' }
    $composeFiles += @('-f','compose.mobile.yaml')
}

function Invoke-MobileCompose {
    docker compose -p $project @composeFiles @args
    if ($LASTEXITCODE) { throw "Docker Compose falhou (exit $LASTEXITCODE)." }
}

try {
    $tool = 'tools/CotaFlow.SecurityTools'
    & $dotnet build $tool -c Release --nologo
    if ($LASTEXITCODE) { throw 'Falha no build da ferramenta de credenciais.' }
    $dll = "$tool/bin/Release/net10.0/CotaFlow.SecurityTools.dll"
    $env:Auth__SigningKeyBase64 = & $dotnet $dll generate-key
    if ($LASTEXITCODE) { throw 'Falha ao gerar a chave JWT.' }
    $credentials = @{}
    foreach ($role in 'Operator','Reviewer','Auditor') {
        $password = [Guid]::NewGuid().ToString('N')
        $hash = $password | & $dotnet $dll hash-password-stdin
        if ($LASTEXITCODE) { throw "Falha ao gerar hash de $role." }
        $credentials[$role] = $password
        Set-Item -Path "Env:Auth__${role}PasswordHash" -Value $hash
    }

    Invoke-MobileCompose up --build --detach --wait --wait-timeout 150
    Get-Content -LiteralPath scripts/sql/load-fixtures.sql -Raw |
        docker compose -p $project @composeFiles exec -T postgres psql -X -v ON_ERROR_STOP=1 -v fixture_rows=24 -U cotaflow -d cotaflow_dev
    if ($LASTEXITCODE) { throw 'Falha ao inserir propostas sintéticas.' }
    if ($Web) {
        $env:COTAFLOW_TEST_AUDITOR_PASSWORD = $credentials['Auditor']
        node scripts/test-mobile-web.mjs $WebPort
        if ($LASTEXITCODE) { throw 'Falha no teste Flutter web com a API local.' }
        return
    }
    if ($Rest) {
        $env:COTAFLOW_TEST_API_PORT = "$Port"
        $env:COTAFLOW_TEST_AUDITOR_PASSWORD = $credentials['Auditor']
        $dartName = if ($IsWindows) { 'dart.bat' } else { 'dart' }
        $dart = Join-Path (Split-Path $flutter) $dartName
        Push-Location -LiteralPath (Join-Path $root 'mobile')
        try {
            & $dart run tool/check_live_api.dart
            if ($LASTEXITCODE) { throw 'Falha na integração REST do Flutter.' }
        } finally {
            Pop-Location
        }
        return
    }
    @{
        COTAFLOW_API_URL = "http://${DeviceHost}:$Port"
        COTAFLOW_TEST_AUDITOR_PASSWORD = $credentials['Auditor']
    } | ConvertTo-Json | Set-Content -LiteralPath $defines -Encoding utf8

    Push-Location -LiteralPath (Join-Path $root 'mobile')
    try {
        & $flutter test integration_test/live_api_test.dart -d $DeviceId "--dart-define-from-file=$defines"
        if ($LASTEXITCODE) { throw 'Falha no teste Android com a API local.' }
    } finally {
        Pop-Location
    }
} finally {
    Remove-Item Env:COTAFLOW_TEST_AUDITOR_PASSWORD,Env:COTAFLOW_TEST_API_PORT -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $defines -ErrorAction SilentlyContinue
    Invoke-MobileCompose down --volumes
    foreach ($image in $env:COTAFLOW_API_IMAGE,$env:COTAFLOW_CATALOG_IMAGE) {
        if (docker image ls --filter "reference=$image" --format '{{.ID}}') { docker image rm $image | Out-Null }
    }
}

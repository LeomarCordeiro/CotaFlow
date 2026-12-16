$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $root ".tools/dotnet/dotnet.exe"
if (!(Test-Path $dotnet)) { $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source }
$project = Join-Path $root "tools/CotaFlow.SecurityTools/CotaFlow.SecurityTools.csproj"
& $dotnet build $project --configuration Release --nologo
if ($LASTEXITCODE -ne 0) { throw "Falha no build da ferramenta de segurança." }
$dll = Join-Path $root "tools/CotaFlow.SecurityTools/bin/Release/net10.0/CotaFlow.SecurityTools.dll"
$key = & $dotnet $dll generate-key
if ($LASTEXITCODE -ne 0 -or -not $key) { throw "Falha gerando chave." }
$hashes = @{}
foreach ($role in @("Operator","Reviewer","Auditor")) {
    Write-Host "Configure senha distinta para $role."
    $hash = & $dotnet $dll hash-password
    if ($LASTEXITCODE -ne 0 -or -not $hash) { throw "Falha ao gerar hash para $role. Use um terminal interativo." }
    $hashes[$role] = $hash
}
$env:Auth__SigningKeyBase64 = $key
$env:Auth__OperatorPasswordHash = $hashes.Operator
$env:Auth__ReviewerPasswordHash = $hashes.Reviewer
$env:Auth__AuditorPasswordHash = $hashes.Auditor
Write-Host "AUTH CONFIGURED: segredos apenas no ambiente deste terminal. Não compartilhe a chave ou os hashes." -ForegroundColor Green

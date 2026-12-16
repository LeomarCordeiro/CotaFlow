param(
    [Parameter(Mandatory=$true)][ValidateSet("create","verify")][string]$Mode,
    [string]$BaseUrl = "http://127.0.0.1:5080",
    [string]$EvidencePath = (Join-Path $PSScriptRoot "../.local/persistence-evidence.json")
)
$ErrorActionPreference = "Stop"
$secret = Read-Host "Senha de operator" -AsSecureString
$password = [System.Net.NetworkCredential]::new("", $secret).Password
$login = Invoke-RestMethod "$BaseUrl/api/v1/auth/login" -Method Post -ContentType "application/json" -Body (@{username="operator"; password=$password} | ConvertTo-Json)
$headers = @{Authorization="Bearer " + $login.accessToken}
Remove-Variable password, secret, login -ErrorAction SilentlyContinue

$health = Invoke-RestMethod "$BaseUrl/health"
if ($health.storage -ne "postgres") { throw "A API precisa estar em modo postgres." }
$ready = Invoke-WebRequest "$BaseUrl/health/ready" -UseBasicParsing
if ([int]$ready.StatusCode -ne 200) { throw "Banco não está pronto." }
if ($Mode -eq "create") {
    $payload = @{groupCode="GRP-PERSIST"; applicantCode="CAND-" + [Guid]::NewGuid().ToString("N").Substring(0,12)} | ConvertTo-Json
    $createKey = [Guid]::NewGuid().ToString("D")
    $headers["Idempotency-Key"] = $createKey
    $p = Invoke-RestMethod "$BaseUrl/api/v1/proposals" -Headers $headers -Method Post -ContentType "application/json" -Body $payload
    $headers["Idempotency-Key"] = [Guid]::NewGuid().ToString("D")
    $p = Invoke-RestMethod "$BaseUrl/api/v1/proposals/$($p.id)/submit" -Headers $headers -Method Post
    if ($p.status -ne "Submitted" -or $p.version -ne 2) { throw "Estado inesperado." }
    $parent = Split-Path -Parent $EvidencePath
    if ($parent -and -not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    @{id=$p.id;status=$p.status;version=$p.version;applicantCode=$p.applicantCode;groupCode=$p.groupCode;createKey=$createKey} |
        ConvertTo-Json | Set-Content -Encoding UTF8 $EvidencePath
    Write-Host "EVIDENCE CREATED. Pare a API, reinicie em modo postgres e execute -Mode verify." -ForegroundColor Yellow
} else {
    if (-not (Test-Path $EvidencePath)) { throw "Execute -Mode create primeiro." }
    $expected = Get-Content $EvidencePath -Raw | ConvertFrom-Json
    $p = Invoke-RestMethod "$BaseUrl/api/v1/proposals/$($expected.id)" -Headers $headers
    if ($p.id -ne $expected.id -or $p.status -ne $expected.status -or
        $p.version -ne $expected.version -or $p.applicantCode -ne $expected.applicantCode) {
        throw "Falha na verificação de persistência."
    }
    $headers["Idempotency-Key"] = $expected.createKey
    $payload = @{groupCode=$expected.groupCode;applicantCode=$expected.applicantCode} | ConvertTo-Json
    $replay = Invoke-RestMethod "$BaseUrl/api/v1/proposals" -Headers $headers -Method Post -ContentType "application/json" -Body $payload
    if ($replay.id -ne $expected.id -or $replay.version -ne 1 -or $replay.status -ne "Draft") { throw "Replay persistido inválido." }
    Write-Host "PERSISTENCE SMOKE OK: proposta e resposta original da criação sobreviveram ao reinício." -ForegroundColor Green
}

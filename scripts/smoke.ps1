param(
    [string]$BaseUrl = "http://127.0.0.1:5080",
    [scriptblock]$PasswordProvider,
    [string]$ExpectedVersion = "1.9.0"
)
$ErrorActionPreference = "Stop"
function Get-LabHeaders([string]$Username) {
    $secret = if ($PasswordProvider) { & $PasswordProvider $Username } else {
        Read-Host "Senha de $Username" -AsSecureString
    }
    $password = [System.Net.NetworkCredential]::new("", $secret).Password
    $payload = @{username=$Username; password=$password} | ConvertTo-Json
    try {
        $login = Invoke-RestMethod "$BaseUrl/api/v1/auth/login" -Method Post -ContentType "application/json" -Body $payload
        return @{Authorization="Bearer " + $login.accessToken}
    } finally { Remove-Variable password, payload, secret -ErrorAction SilentlyContinue }
}
function Assert-HttpError([scriptblock]$Action, [int]$Expected) {
    try {
        & $Action | Out-Null
        throw "Era esperado HTTP $Expected."
    } catch {
        if (-not $_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne $Expected) { throw }
    }
}
$health = Invoke-RestMethod "$BaseUrl/health"
if ($health.version -ne $ExpectedVersion) { throw "Versão inesperada (esperada $ExpectedVersion)." }
Assert-HttpError { Invoke-RestMethod "$BaseUrl/api/v1/proposals" } 401
$op = Get-LabHeaders "operator"
$reviewer = Get-LabHeaders "reviewer"
$auditor = Get-LabHeaders "auditor"
$body = @{groupCode="GRP-DEMO"; applicantCode="CAND-DEMO"} | ConvertTo-Json
$op["Idempotency-Key"] = [Guid]::NewGuid().ToString("D")
$p = Invoke-RestMethod "$BaseUrl/api/v1/proposals" -Headers $op -Method Post -ContentType "application/json" -Body $body
$id = $p.id
$duplicate = Invoke-RestMethod "$BaseUrl/api/v1/proposals" -Headers $op -Method Post -ContentType "application/json" -Body $body
if ($duplicate.id -ne $id -or $duplicate.version -ne 1) { throw "Replay de criação inválido." }
$changed = @{groupCode="GRP-DEMO"; applicantCode="CAND-OTHER"} | ConvertTo-Json
Assert-HttpError { Invoke-RestMethod "$BaseUrl/api/v1/proposals" -Headers $op -Method Post -ContentType "application/json" -Body $changed } 409
$op["Idempotency-Key"] = [Guid]::NewGuid().ToString("D")
$reviewer["Idempotency-Key"] = [Guid]::NewGuid().ToString("D")
Assert-HttpError { Invoke-RestMethod "$BaseUrl/api/v1/proposals/$id/approve" -Headers $op -Method Post } 403
Assert-HttpError { Invoke-RestMethod "$BaseUrl/api/v1/proposals/$id/approve" -Headers $reviewer -Method Post } 409
$p = Invoke-RestMethod "$BaseUrl/api/v1/proposals/$id/submit" -Headers $op -Method Post
if ($p.status -ne "Submitted") { throw "Envio inválido." }
$p = Invoke-RestMethod "$BaseUrl/api/v1/proposals/$id/approve" -Headers $reviewer -Method Post
if ($p.status -ne "Approved") { throw "Aprovação inválida." }
Assert-HttpError { Invoke-RestMethod "$BaseUrl/api/v1/proposals/$id/audit" -Headers $op } 403
$history = Invoke-RestMethod "$BaseUrl/api/v1/proposals/$id/audit" -Headers $auditor
if ($history.Count -ne 3 -or $history[-1].action -ne "Approved" -or $history[-1].actorSubject -ne "reviewer") { throw "Auditoria inconsistente." }
Write-Host "SMOKE OK v${ExpectedVersion}: 401, 403, 409, replay, aprovação e 3 eventos de auditoria." -ForegroundColor Green

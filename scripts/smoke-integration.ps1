param([string]$BaseUrl="http://127.0.0.1:5080")
$ErrorActionPreference = "Stop"
$secret = Read-Host "Senha de operator" -AsSecureString
$password = [System.Net.NetworkCredential]::new("", $secret).Password
$login = Invoke-RestMethod "$BaseUrl/api/v1/auth/login" -Method Post -ContentType "application/json" -Body (@{username="operator";password=$password}|ConvertTo-Json)
$headers = @{Authorization="Bearer " + $login.accessToken}
Remove-Variable password,secret,login -ErrorAction SilentlyContinue
function Post-Group([string]$Code) {
    $headers["Idempotency-Key"]=[Guid]::NewGuid().ToString("D")
    Invoke-RestMethod "$BaseUrl/api/v1/proposals" -Headers $headers -Method Post -ContentType "application/json" -Body (@{groupCode=$Code;applicantCode="CAND-LAB"}|ConvertTo-Json)
}
function Expect-Error([string]$Code,[int]$Expected) {
    try {
        Post-Group $Code | Out-Null
        throw "Era esperado HTTP $Expected."
    } catch {
        if (-not $_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne $Expected) { throw }
    }
}
$p = Post-Group "GRP-FLAKY"
if ($p.status -ne "Draft") { throw "Integração transitória falhou." }
Expect-Error "GRP-CLOSED" 422
Expect-Error "GRP-MISSING" 422
Expect-Error "GRP-SLOW" 504
Write-Host "INTEGRATION SMOKE OK: grupo externo, indisponibilidade de negócio e timeout. GRP-FLAKY retorna 503 na primeira consulta após iniciar o mock." -ForegroundColor Green

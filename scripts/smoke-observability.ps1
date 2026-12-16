param([string]$BaseUrl = "http://127.0.0.1:5080")
$ErrorActionPreference = "Stop"
$health = Invoke-WebRequest "$BaseUrl/health" -UseBasicParsing
$trace = $health.Headers["X-Trace-Id"] | Select-Object -First 1
if (-not $trace) { throw "Header X-Trace-Id ausente em /health." }
Write-Host "Health trace: $trace"
$secret = Read-Host "Senha de operator" -AsSecureString
$password = [System.Net.NetworkCredential]::new("", $secret).Password
$login = Invoke-RestMethod "$BaseUrl/api/v1/auth/login" -Method Post -ContentType "application/json" -Body (@{username="operator";password=$password}|ConvertTo-Json)
$headers = @{Authorization="Bearer " + $login.accessToken; "Idempotency-Key"=[Guid]::NewGuid().ToString("D")}
Remove-Variable password,secret,login -ErrorAction SilentlyContinue

try {
    Invoke-WebRequest "$BaseUrl/api/v1/proposals" -UseBasicParsing -Headers $headers -Method Post -ContentType "application/json" -Body (@{groupCode="GRP-SLOW";applicantCode="CAND-OBS"}|ConvertTo-Json) | Out-Null
    throw "Era esperado HTTP 504."
} catch {
    if (-not $_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 504) { throw }
    $response = $_.Exception.Response
    if ($response.Headers -is [System.Net.WebHeaderCollection]) {
        $failureTrace = $response.Headers["X-Trace-Id"]
    } else {
        $values = $null
        if (-not $response.Headers.TryGetValues("X-Trace-Id", [ref]$values)) { throw "Trace header ausente na falha." }
        $failureTrace = $values | Select-Object -First 1
    }
    if (-not $failureTrace) { throw "Trace header ausente na falha." }
    Write-Host "Timeout trace: $failureTrace (HTTP 504). Procure o mesmo ID nos logs da API e nos spans do catálogo."
}
Write-Host "OBSERVABILITY SMOKE OK: header de rastreamento e falha correlacionável." -ForegroundColor Green

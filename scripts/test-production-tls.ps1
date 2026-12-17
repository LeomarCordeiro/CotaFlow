# Run in a separate PowerShell process. Requires Docker Desktop and curl.
param(
    [int]$HttpsPort = 16390,
    [int]$HttpPort = 16391,
    [string]$OidcAuthority = 'https://idp.cotaflow.example',
    [string]$OidcRootPath,
    [string[]]$BrowserOrigins = @(),
    [scriptblock]$AfterReady
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dotnet = Join-Path $root '.tools/dotnet/dotnet.exe'
if (!(Test-Path $dotnet)) {
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
}
$api = Join-Path $root 'src/CotaFlow.Api/bin/Release/net10.0/CotaFlow.Api.dll'
if (!(Test-Path $api)) { throw 'Compile a solução em Release antes do smoke TLS.' }

$name = "cotaflow-prod-tls-$([Guid]::NewGuid().ToString('N').Substring(0,12))"
$work = (New-Item -ItemType Directory -Path (Join-Path $root ".local/$name") -Force).FullName
$env:POSTGRES_PASSWORD = [Guid]::NewGuid().ToString('N')
$process = $null
$created = $false
try {
    $init = @'
set -eu
mkdir /certs
openssl req -x509 -nodes -newkey rsa:2048 -days 1 -subj /CN=localhost -addext subjectAltName=DNS:localhost -keyout /certs/server.key -out /certs/server.crt 2>/dev/null
chown -R postgres:postgres /certs
chmod 600 /certs/server.key
exec docker-entrypoint.sh postgres -c ssl=on -c ssl_cert_file=/certs/server.crt -c ssl_key_file=/certs/server.key
'@
    docker run -d --name $name -p '127.0.0.1::5432' -e POSTGRES_PASSWORD -e POSTGRES_DB=cotaflow_tls `
        --mount "type=bind,source=$root/migrations,target=/docker-entrypoint-initdb.d,readonly" `
        --entrypoint bash postgres:18 -c ($init -replace [char]13,'') | Out-Null
    if ($LASTEXITCODE) { throw 'Falha ao criar o PostgreSQL isolado.' }
    $created = $true
    $dbPort = (docker port $name '5432/tcp').Split(':')[-1]
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        docker cp "$($name):/certs/server.crt" "$work/pg.crt" 2>$null
        if (!$LASTEXITCODE) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($LASTEXITCODE) { throw 'Certificado do PostgreSQL indisponível.' }

    $key = [System.Security.Cryptography.RSA]::Create(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $key,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddDnsName('localhost')
    $request.CertificateExtensions.Add($san.Build())
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
    $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddHours(1))
    $secret = [Guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllBytes("$work/api.pfx", $certificate.Export('Pfx', $secret))
    [IO.File]::WriteAllText("$work/api.crt", $certificate.ExportCertificatePem())
    $certificate.Dispose()
    $key.Dispose()

    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_URLS = "https://127.0.0.1:$HttpsPort;http://127.0.0.1:$HttpPort"
    $env:ASPNETCORE_Kestrel__Certificates__Default__Path = "$work/api.pfx"
    $env:ASPNETCORE_Kestrel__Certificates__Default__Password = $secret
    $env:Security__Profile = 'production'
    $env:Security__PublicHost = 'localhost'
    $env:Security__TrustedProxy = ''
    $env:Security__Oidc__Authority = $OidcAuthority
    $env:Security__Oidc__RootCertificatePath = $OidcRootPath
    $env:Security__Oidc__Audience = 'cotaflow-api'
    $env:Security__Oidc__Scope = 'proposals'
    for ($index = 0; $index -lt $BrowserOrigins.Count; $index++) {
        Set-Item -Path "Env:Security__Cors__AllowedOrigins__${index}" -Value $BrowserOrigins[$index]
    }
    $env:Catalog__BaseUrl = 'https://catalog.cotaflow.example/'
    $env:Storage__Provider = 'postgres'
    $env:Outbox__Enabled = 'false'
    $env:Attachments__Enabled = 'false'
    $env:ProposalCache__Enabled = 'false'
    $env:Telemetry__Exporter = 'none'
    $env:ConnectionStrings__CotaFlow = "Host=localhost;Port=$dbPort;Database=cotaflow_tls;Username=postgres;Password=$($env:POSTGRES_PASSWORD);SSL Mode=VerifyFull;Root Certificate=$work/pg.crt"
    $process = Start-Process -FilePath $dotnet -ArgumentList ('"{0}"' -f $api) -WorkingDirectory $root `
        -WindowStyle Hidden -PassThru -RedirectStandardOutput "$work/stdout.log" -RedirectStandardError "$work/stderr.log"
    $curl = (Get-Command curl.exe -CommandType Application -ErrorAction Stop).Source
    $curlOptions = @('--silent', '--ipv4', '--cacert', "$work/api.crt", '--max-time', '3')
    $https = "https://localhost:$HttpsPort"
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $status = & $curl @curlOptions -o NUL -w '%{http_code}' "$https/health/ready"
        if ($status -eq '200' -or $process.HasExited) { break }
        Start-Sleep -Milliseconds 700
    }
    if ($status -ne '200') { throw "Readiness PostgreSQL VerifyFull falhou (HTTP $status)." }
    $headers = & $curl @curlOptions -D - -o NUL "$https/health"
    if (!($headers -match '^Strict-Transport-Security: max-age=31536000')) { throw 'HSTS ausente.' }
    $plaintext = & $curl --silent --ipv4 --max-time 3 -o NUL -w '%{http_code}' "http://localhost:$HttpPort/health"
    $login = & $curl @curlOptions -X POST -o NUL -w '%{http_code}' "$https/api/v1/auth/login"
    $anonymous = & $curl @curlOptions -o NUL -w '%{http_code}' "$https/api/v1/proposals"
    if ($plaintext -ne '400' -or $login -ne '404' -or $anonymous -ne '401') {
        throw "Status inesperados no smoke (HTTP $plaintext, login $login, propostas $anonymous)."
    }
    'PRODUCTION TLS OK: HTTPS, HSTS, PostgreSQL VerifyFull, HTTP 400, login local 404 e propostas sem token 401.'
    if ($AfterReady) { & $AfterReady $name "$work/api.crt" }
}
finally {
    if ($process -and !$process.HasExited) {
        Stop-Process -Id $process.Id
        $process.WaitForExit()
    }
    if ($created) { docker rm -f -v $name | Out-Null }
    Get-ChildItem -LiteralPath $work -File | Remove-Item
    Remove-Item -LiteralPath $work
}

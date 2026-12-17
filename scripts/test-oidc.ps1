# Windows local integration test. Run in a separate PowerShell 7 process.
param([switch]$SkipBuild, [string]$AndroidDevice, [switch]$DedicatedAndroidAvd)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location -LiteralPath $root
$name = "cotaflow-oidc-$([Guid]::NewGuid().ToString('N').Substring(0,12))"
$oidcWork = (New-Item -ItemType Directory -Path (Join-Path $root ".local/$name") -Force).FullName
$idp = 'https://localhost:16443'
$authority = "$idp/realms/cotaflow"
$react = 'https://localhost:16444'
$flutterWeb = 'https://localhost:16445'
$apiOrigin = 'https://localhost:16390'
$password = [Guid]::NewGuid().ToString('N')
$created = $false
$crlProcess = $null
$env:COTAFLOW_TEST_OIDC_PASSWORD = $password
try {
    if (!$SkipBuild -and !$AndroidDevice) {
        $env:VITE_COTAFLOW_LOGIN_MODE = 'oidc'
        $env:VITE_COTAFLOW_OIDC_AUTHORITY = $authority
        $env:VITE_COTAFLOW_OIDC_CLIENT_ID = 'cotaflow-react'
        $env:VITE_COTAFLOW_OIDC_SCOPE = 'proposals'
        $env:VITE_COTAFLOW_API_ORIGIN = $apiOrigin
        npm.cmd --prefix frontend run build
        if ($LASTEXITCODE) { throw 'Falha no build OIDC do React.' }

        $flutter = Join-Path $root '.tools/flutter/bin/flutter.bat'
        if (!(Test-Path $flutter)) { $flutter = (Get-Command flutter -CommandType Application -ErrorAction Stop).Source }
        Push-Location mobile
        try {
            & $flutter build web --no-web-resources-cdn --dart-define=COTAFLOW_AUTH=oidc `
                "--dart-define=COTAFLOW_OIDC_AUTHORITY=$authority" --dart-define=COTAFLOW_OIDC_SCOPE=proposals `
                --dart-define=COTAFLOW_OIDC_CLIENT_ID=cotaflow-flutter-web "--dart-define=COTAFLOW_API_URL=$apiOrigin"
            if ($LASTEXITCODE) { throw 'Falha no build OIDC do Flutter Web.' }
        } finally { Pop-Location }
    }
    if (!$SkipBuild -and $AndroidDevice) {
        $flutter = Join-Path $root '.tools/flutter/bin/flutter.bat'
        if (!(Test-Path $flutter)) { $flutter = (Get-Command flutter -CommandType Application -ErrorAction Stop).Source }
        Push-Location mobile
        try {
            & $flutter build apk --debug --dart-define=COTAFLOW_AUTH=oidc `
                "--dart-define=COTAFLOW_OIDC_AUTHORITY=$authority" --dart-define=COTAFLOW_OIDC_SCOPE=proposals `
                --dart-define=COTAFLOW_OIDC_CLIENT_ID=cotaflow-android "--dart-define=COTAFLOW_API_URL=$apiOrigin"
            if ($LASTEXITCODE) { throw 'Falha no build OIDC para Android.' }
        } finally { Pop-Location }
    }

    $key = [System.Security.Cryptography.RSA]::Create(2048)
    $issuerKey = [System.Security.Cryptography.RSA]::Create(2048)
    $issuerRequest = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$name", $issuerKey,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $issuerRequest.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
    $issuerRequest.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new('KeyCertSign, CrlSign', $true))
    $issuerRequest.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($issuerRequest.PublicKey, $false))
    $start = [DateTimeOffset]::UtcNow.AddMinutes(-5)
    $issuerCertificate = $issuerRequest.CreateSelfSigned($start, $start.AddHours(2))
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $key,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddDnsName('localhost')
    $request.CertificateExtensions.Add($san.Build())
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new('DigitalSignature, KeyEncipherment', $true))
    $serverUsage = [System.Security.Cryptography.OidCollection]::new()
    [void]$serverUsage.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($serverUsage, $false))
    $crlUrl = 'http://127.0.0.1:16446/cotaflow.crl'
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.CertificateRevocationListBuilder]::BuildCrlDistributionPointExtension([string[]]@($crlUrl), $false))
    $certificate = $request.Create($issuerCertificate, $start, $start.AddHours(1), [Guid]::NewGuid().ToByteArray())
    [IO.File]::WriteAllText("$oidcWork/ca.crt", $issuerCertificate.ExportCertificatePem())
    [IO.File]::WriteAllText("$oidcWork/server.crt", $certificate.ExportCertificatePem())
    [IO.File]::WriteAllText("$oidcWork/server.key", $key.ExportPkcs8PrivateKeyPem())
    $crl = [System.Security.Cryptography.X509Certificates.CertificateRevocationListBuilder]::new()
    [IO.File]::WriteAllBytes("$oidcWork/ca.crl", $crl.Build($issuerCertificate, 1, $start.AddHours(1),
        [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1, $start))
    $certificate.Dispose()
    $issuerCertificate.Dispose()
    $key.Dispose()
    $issuerKey.Dispose()
    $node = (Get-Command node -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $crlProcess = Start-Process -FilePath $node -ArgumentList @(
        ('"{0}"' -f "$PSScriptRoot/test-oidc-crl.mjs"), ('"{0}"' -f "$oidcWork/ca.crl")
    ) -WindowStyle Hidden -PassThru

    function New-PublicClient([string]$Id, [string]$Callback, [string]$Origin) {
        @{
            clientId = $Id; publicClient = $true; protocol = 'openid-connect'
            standardFlowEnabled = $true; directAccessGrantsEnabled = $false; implicitFlowEnabled = $false
            redirectUris = @($Callback); webOrigins = @(if ($Origin) { $Origin })
            defaultClientScopes = @('basic', 'profile'); optionalClientScopes = @('proposals')
            attributes = @{ 'pkce.code.challenge.method' = 'S256'; 'use.refresh.tokens' = 'false' }
        }
    }
    $realm = @{
        realm = 'cotaflow'; enabled = $true; sslRequired = 'all'
        clients = @(
            (New-PublicClient 'cotaflow-react' "$react/auth/callback" $react)
            (New-PublicClient 'cotaflow-flutter-web' "$flutterWeb/auth-redirect.html" $flutterWeb)
            (New-PublicClient 'cotaflow-android' 'br.com.leomarcordeiro.cotaflow:/oauth2redirect' '')
        )
        clientScopes = @(@{
            name = 'basic'; protocol = 'openid-connect'
            attributes = @{ 'include.in.token.scope' = 'false' }
            protocolMappers = @(@{
                name = 'subject'; protocol = 'openid-connect'; protocolMapper = 'oidc-sub-mapper'
                config = @{ 'access.token.claim' = 'true' }
            })
        }, @{
            name = 'profile'; protocol = 'openid-connect'
            attributes = @{ 'include.in.token.scope' = 'true' }
            protocolMappers = @(@{
                name = 'username'; protocol = 'openid-connect'; protocolMapper = 'oidc-usermodel-property-mapper'
                config = @{
                    'user.attribute' = 'username'; 'claim.name' = 'preferred_username'; 'jsonType.label' = 'String'
                    'id.token.claim' = 'true'
                }
            })
        }, @{
            name = 'proposals'; protocol = 'openid-connect'
            attributes = @{ 'include.in.token.scope' = 'true' }
            protocolMappers = @(
                @{
                    name = 'api-audience'; protocol = 'openid-connect'; protocolMapper = 'oidc-audience-mapper'
                    config = @{ 'included.custom.audience' = 'cotaflow-api'; 'access.token.claim' = 'true' }
                }
                @{
                    name = 'proposal-role'; protocol = 'openid-connect'; protocolMapper = 'oidc-usermodel-attribute-mapper'
                    config = @{
                        'user.attribute' = 'cotaflow_role'; 'claim.name' = 'role'; 'jsonType.label' = 'String'
                        multivalued = 'false'; 'access.token.claim' = 'true'
                    }
                }
            )
        })
        users = @(foreach ($role in 'Operator', 'Reviewer', 'Auditor') {
            @{
                username = $role.ToLowerInvariant(); enabled = $true
                firstName = $role; lastName = 'CotaFlow'; email = "$($role.ToLowerInvariant())@example.test"
                attributes = @{ cotaflow_role = @($role) }
                credentials = @(@{ type = 'password'; value = $password; temporary = $false })
            }
        })
    }
    $realm | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath "$oidcWork/cotaflow-realm.json" -Encoding utf8
    docker run -d --name $name -p '127.0.0.1:16443:8443' `
        --mount "type=bind,source=$oidcWork,target=/opt/keycloak/data/import,readonly" `
        quay.io/keycloak/keycloak:26.5.5@sha256:a7b0cb7a43a1235a61872883414d3f1d9a3ceac9df6e5907bd12202778a6265c `
        start-dev --import-realm --http-enabled=false "--hostname=$idp" `
        --https-certificate-file=/opt/keycloak/data/import/server.crt `
        --https-certificate-key-file=/opt/keycloak/data/import/server.key | Out-Null
    if ($LASTEXITCODE) { throw 'Falha ao criar o Keycloak descartável.' }
    $created = $true
    for ($attempt = 0; $attempt -lt 75; $attempt++) {
        if ($crlProcess.HasExited) { throw 'O servidor local da lista de revogação não iniciou.' }
        $status = curl.exe --silent --ipv4 --cacert "$oidcWork/ca.crt" --max-time 2 -o NUL -w '%{http_code}' "$authority/.well-known/openid-configuration"
        if ($status -eq '200') { break }
        Start-Sleep -Seconds 1
    }
    if ($status -ne '200') { throw "Descoberta Keycloak não disponível (HTTP $status)." }

    & "$PSScriptRoot/test-production-tls.ps1" -OidcAuthority $authority -OidcRootPath "$oidcWork/ca.crt" -BrowserOrigins @($react, $flutterWeb) -AfterReady {
        param($databaseContainer, $apiCertificate)
        Get-Content -LiteralPath "$PSScriptRoot/sql/load-fixtures.sql" -Raw |
            docker exec -i $databaseContainer psql -X -v ON_ERROR_STOP=1 -v fixture_rows=1 -U postgres -d cotaflow_tls
        if ($LASTEXITCODE) { throw 'Falha ao preparar a proposta sintética.' }
        if ($AndroidDevice) {
            & "$PSScriptRoot/test-oidc-android.ps1" -Device $AndroidDevice -ApiCertificate $apiCertificate `
                -IssuerCertificate "$oidcWork/ca.crt" -DedicatedAvd:$DedicatedAndroidAvd
        } else {
            node "$PSScriptRoot/test-oidc-web.mjs" $oidcWork $react $flutterWeb $apiOrigin
            if ($LASTEXITCODE) { throw 'Falha no teste dos clientes OIDC.' }
        }
    }
} finally {
    if ($crlProcess -and !$crlProcess.HasExited) { Stop-Process -Id $crlProcess.Id }
    if ($created) { docker rm -f -v $name | Out-Null }
    Get-ChildItem -LiteralPath $oidcWork -File | Remove-Item
    Remove-Item -LiteralPath $oidcWork
    Remove-Item Env:COTAFLOW_TEST_OIDC_PASSWORD -ErrorAction SilentlyContinue
}

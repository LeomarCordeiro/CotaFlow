param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-\d+$')][string]$Device,
    [Parameter(Mandatory)][string]$ApiCertificate,
    [Parameter(Mandatory)][string]$IssuerCertificate,
    [switch]$DedicatedAvd
)
$ErrorActionPreference = 'Stop'
$port = $Device.Substring('emulator-'.Length)
$instance = Get-CimInstance Win32_Process -Filter "Name = 'emulator.exe' OR Name = 'qemu-system-x86_64-headless.exe'" |
    Where-Object { $_.CommandLine -match "(?:^|\s)-port\s+$port(?:\s|$)" -and $_.CommandLine -match '(?:^|\s)-read-only(?:\s|$)' }
if (!$instance -and !$DedicatedAvd) { throw 'Use um AVD de teste somente leitura ou indique um AVD dedicado.' }
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA/Android/Sdk" }
$adb = Join-Path $sdk 'platform-tools/adb.exe'
$apk = Join-Path $PSScriptRoot '../mobile/build/app/outputs/flutter-apk/app-debug.apk'
$openssl = (Get-Command openssl -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$openssl) { $openssl = 'C:/Program Files/Git/usr/bin/openssl.exe' }
$stage = "/data/local/tmp/cotaflow-oidc-$([Guid]::NewGuid().ToString('N').Substring(0,12))"
$package = 'br.com.leomarcordeiro.cotaflow_mobile'
$certStore = '/apex/com.android.conscrypt/cacerts'
$certStores = @($certStore, '/system/etc/security/cacerts')
$mounts = @()
$reverses = @()
$rooted = $false
$browserForward = $null
$browserCertificate = $null
$createdUserStore = $false

function Invoke-Adb {
    & $adb -s $Device @args
    if ($LASTEXITCODE) { throw 'Um comando ADB do teste OIDC falhou.' }
}

function Find-Node([string]$Pattern) {
    $xml = $null
    for ($i = 0; $i -lt 10; $i++) {
        $dump = "$stage.xml"
        $markup = (Invoke-Adb shell "rm -f $dump; uiautomator dump $dump >/dev/null 2>&1; if [ -s $dump ]; then cat $dump; fi") -join ''
        if (!$markup) {
            Start-Sleep -Milliseconds 700
            continue
        }
        $xml = [xml]$markup
        $match = $xml.SelectNodes('//node') | Where-Object {
            $_.GetAttribute('text') -match $Pattern -or
            $_.GetAttribute('content-desc') -match $Pattern -or
            $_.GetAttribute('resource-id') -match $Pattern
        } | Select-Object -First 1
        if ($match) { return $match }
        Start-Sleep -Milliseconds 700
    }
    $resources = if ($xml) {
        $xml.SelectNodes('//node') | ForEach-Object { $_.GetAttribute('resource-id') } |
            Where-Object { $_ } | Select-Object -Unique -First 25
    }
    $browserStatus = if ($xml) {
        $xml.SelectNodes('//node') | ForEach-Object { $_.GetAttribute('text') } |
            Select-String -Pattern '^NET::ERR_[A-Z_]+$|^Your connection is not private$|^This site can.t be reached$|^Sign in to your account$' |
            Select-Object -ExpandProperty Line -Unique
    }
    throw "Controle Android não encontrado para o teste: $Pattern. Recursos visíveis: $($resources -join ', '). Estado: $($browserStatus -join ', ')."
}

function Tap-Control($node) {
    if ($node.GetAttribute('bounds') -notmatch '^\[(\d+),(\d+)\]\[(\d+),(\d+)\]$') {
        throw 'A posição do controle Android não está disponível.'
    }
    $x = ([int]$Matches[1] + [int]$Matches[3]) / 2
    $y = ([int]$Matches[2] + [int]$Matches[4]) / 2
    Invoke-Adb shell input tap ([int]$x) ([int]$y) | Out-Null
}

function Tap-Node([string]$Pattern) { Tap-Control (Find-Node $Pattern) }

try {
    Invoke-Adb root | Out-Null
    Invoke-Adb wait-for-device
    $rooted = (Invoke-Adb shell id -u) -eq '0'
    if (!$rooted) { throw 'O emulador descartável deve usar uma imagem Android depurável.' }
    Invoke-Adb shell mkdir $stage
    Invoke-Adb shell "cp $certStore/* $stage/"
    $hashCounts = @{}
    $userId = (Invoke-Adb shell am get-current-user).Trim()
    if ($userId -notmatch '^\d+$') { throw 'Usuário Android inválido.' }
    $userStore = "/data/misc/user/$userId/cacerts-added"
    foreach ($certificate in $ApiCertificate, $IssuerCertificate) {
        $hash = & $openssl x509 -subject_hash_old -noout -in $certificate
        if ($LASTEXITCODE -or $hash -notmatch '^[0-9a-f]{8}$') { throw 'Não foi possível ler o certificado de teste.' }
        $index = [int]$hashCounts[$hash]
        $hashCounts[$hash] = $index + 1
        Invoke-Adb push $certificate "$stage/$hash.$index" | Out-Null
        if ($certificate -eq $IssuerCertificate) {
            if ((Invoke-Adb shell "if [ -d $userStore ]; then echo present; fi") -ne 'present') {
                Invoke-Adb shell "mkdir -m 755 $userStore && chown system:system $userStore && restorecon $userStore"
                $createdUserStore = $true
            }
            $nextCertificate = 'i=0; while [ -e {0}/{1}.$i ]; do i=$((i+1)); done; echo {0}/{1}.$i' -f $userStore, $hash
            $browserCertificate = (Invoke-Adb shell $nextCertificate)
            if ($browserCertificate -notmatch "^$userStore/$hash\.\d+$") {
                throw 'Caminho da CA temporária do navegador inválido.'
            }
            Invoke-Adb shell "cp $stage/$hash.$index $browserCertificate && chmod 644 $browserCertificate && restorecon $browserCertificate"
        }
    }
    Invoke-Adb shell "chmod 755 $stage && chmod 644 $stage/* && chcon u:object_r:system_security_cacerts_file:s0 $stage $stage/*"
    $zygotes = ((Invoke-Adb shell pidof zygote64 zygote) -join ' ').Trim().Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
    if (!$zygotes.Count) { throw 'Nenhum zygote Android encontrado.' }
    foreach ($zygote in $zygotes) {
        foreach ($store in $certStores) {
            Invoke-Adb shell "nsenter -t $zygote -m -- mount -o bind $stage $store"
            $mounts += @{ Zygote = $zygote; Store = $store }
        }
    }
    foreach ($endpointPort in 16390, 16443, 16446) {
        Invoke-Adb reverse "tcp:$endpointPort" "tcp:$endpointPort" | Out-Null
        $reverses += $endpointPort
    }
    Invoke-Adb install -r $apk | Out-Null
    Invoke-Adb shell am force-stop com.android.chrome
    Invoke-Adb shell am force-stop $package
    Invoke-Adb shell input keyevent KEYCODE_WAKEUP
    Invoke-Adb shell wm dismiss-keyguard
    Invoke-Adb shell am start -n "$package/.MainActivity" | Out-Null
    Tap-Node '^Entrar com o provedor de identidade$'
    $browserForward = (Invoke-Adb forward tcp:0 localabstract:chrome_devtools_remote | Select-Object -Last 1)
    for ($attempt = 0; $attempt -lt 15; $attempt++) {
        $browserStatus = curl.exe --silent --max-time 1 -o NUL -w '%{http_code}' "http://127.0.0.1:$browserForward/json/version"
        if ($browserStatus -eq '200') { break }
        Start-Sleep -Seconds 1
    }
    if ($browserStatus -ne '200') { throw 'O Chrome do emulador não disponibilizou a conexão DevTools por ADB.' }
    node "$PSScriptRoot/test-oidc-android-browser.mjs" $browserForward
    if ($LASTEXITCODE) { throw 'Falha ao efetuar login na aba do Keycloak do emulador.' }
    $result = Find-Node 'LOAD-1|Sua sessão expirou|Não foi possível concluir o login'
    if (($result.GetAttribute('text') + $result.GetAttribute('content-desc')) -notmatch 'LOAD-1') {
        throw 'O app recebeu o retorno OIDC, mas a sessão não conseguiu consultar a proposta.'
    }
    Find-Node 'Sessão de auditor' | Out-Null
    Tap-Node '^Sair$'
    Find-Node '^Entrar com o provedor de identidade$' | Out-Null
    'FLUTTER ANDROID OIDC OK: navegador do sistema, retorno, consulta autenticada e logout.'
} finally {
    if ($rooted) {
        & $adb -s $Device shell am force-stop $package | Out-Null
        & $adb -s $Device shell am force-stop com.android.chrome | Out-Null
        if ($browserForward) { & $adb -s $Device forward --remove "tcp:$browserForward" | Out-Null }
        foreach ($endpointPort in $reverses) { & $adb -s $Device reverse --remove "tcp:$endpointPort" | Out-Null }
        foreach ($mount in $mounts) {
            & $adb -s $Device shell "nsenter -t $($mount.Zygote) -m -- umount $($mount.Store)" | Out-Null
        }
        if ($browserCertificate) { & $adb -s $Device shell rm -f $browserCertificate | Out-Null }
        if ($createdUserStore) { & $adb -s $Device shell rmdir $userStore | Out-Null }
        & $adb -s $Device shell "rm -f $stage.xml $stage/*; rmdir $stage" | Out-Null
        & $adb -s $Device unroot | Out-Null
    }
}

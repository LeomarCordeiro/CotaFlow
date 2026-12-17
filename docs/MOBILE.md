# CotaFlow Mobile v1.9.0

O cliente Flutter em `mobile/` usa o login e as consultas da API existente. Operator, Reviewer e Auditor podem consultar propostas com os papéis validados pelo backend. O app permite filtrar por situação, navegar entre páginas e abrir os detalhes de uma proposta, incluindo o motivo de rejeição quando disponível.

- **Operator** pode cadastrar propostas e enviar rascunhos para análise.
- **Reviewer** pode aprovar ou rejeitar propostas em análise. A rejeição exige motivo.
- **Auditor** consulta o histórico no detalhe da proposta.

A interface usa o papel do access token para exibir as ações. A API autoriza cada operação e registra as alterações. Os comandos usam chaves de idempotência.

A sessão fica em memória e termina por expiração, HTTP 401 ou logout. Um HTTP 403 preserva a sessão e apresenta a mensagem de acesso negado. A senha não é armazenada. Para uma API fora do laboratório, configure uma origem HTTPS.

Use o [guia OIDC](OIDC.md) para compilar o Android ou a prévia web com o login do provedor de identidade e a API em perfil de produção.

## Executar no Android

Use Flutter 3.50 ou posterior, o SDK Android e um emulador. No Windows deste workspace, o Flutter 3.50.3 foi instalado em `.tools/flutter/bin`. Para disponibilizá-lo no terminal atual a partir da raiz, execute `$env:Path = "$(Join-Path $PWD '.tools/flutter/bin');$env:Path"`. O backend usa as contas de laboratório criadas no mesmo terminal. [Configuração do Android](https://docs.flutter.dev/platform-integration/android/setup) · [Configuração da API e das credenciais](RELEASE-1.0.md#execução-local)

Na raiz do repositório, com as credenciais da API configuradas:

```powershell
docker compose up --build --wait
Push-Location mobile
flutter pub get
flutter run -d emulator-5554 --dart-define=COTAFLOW_API_URL=http://10.0.2.2:5080
Pop-Location
```

Substitua `emulator-5554` pelo ID apresentado por `flutter devices`. A origem `10.0.2.2` permite ao emulador Android acessar a API em loopback no host. Para um aparelho Android conectado por USB, o laboratório também pode usar `adb reverse tcp:5080 tcp:5080` e `--dart-define=COTAFLOW_API_URL=http://127.0.0.1:5080`. As permissões para HTTP local ficam no manifesto de debug. [Rede do emulador Android](https://developer.android.com/studio/run/emulator-networking)

## Prévia web

O overlay serve a compilação Flutter e encaminha a API pela mesma origem. A partir da raiz, com as credenciais locais configuradas:

```powershell
Push-Location mobile
flutter pub get
flutter build web --no-web-resources-cdn
Pop-Location
docker compose -f compose.yaml -f compose.mobile.yaml up --build --wait
```

Abra [127.0.0.1:16271](http://127.0.0.1:16271). O app usa a origem da página para a API quando `COTAFLOW_API_URL` está ausente. [Build web do Flutter](https://docs.flutter.dev/deployment/web)

## Testes

```powershell
Push-Location mobile
flutter analyze
flutter test
Pop-Location
pwsh -NoProfile -File scripts/test-mobile.ps1 -DeviceId emulator-5554
```

O teste no emulador sobe uma API, um PostgreSQL e contas descartáveis em um projeto Docker isolado. Ele verifica login inválido e válido, paginação, filtro, detalhe e logout. Os dados de teste são sintéticos. O script remove os recursos temporários ao encerrar.

No Windows, também é possível executar o fluxo pelo Microsoft Edge após compilar a prévia web e instalar o Playwright. O GitHub Actions executa a análise, os testes Flutter de interface, o build web e a integração do adaptador Dart com a API real via `scripts/test-mobile.ps1 -Rest`.

```powershell
npm.cmd --prefix frontend ci
pwsh -NoProfile -File scripts/test-mobile.ps1 -Web
```

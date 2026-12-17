# Login OIDC nos clientes CotaFlow

O React, o Flutter Android e a prévia Flutter Web podem entrar pelo provedor de identidade e enviar o access token à API no perfil de produção. O fluxo usa Authorization Code com PKCE S256. Cada distribuição usa um cliente público próprio, sem segredo embutido. [Configuração de produção da API](PRODUCTION.md)

## Configuração do provedor

Cadastre os redirecionamentos e origens com valores exatos. Os caminhos web abaixo assumem que o aplicativo é servido na raiz da origem HTTPS.

| Cliente público | Redirecionamento |
|---|---|
| React | `https://<origem-react>/auth/callback` |
| Flutter Web | `https://<origem-flutter>/auth-redirect.html` |
| Flutter Android | `br.com.leomarcordeiro.cotaflow:/oauth2redirect` |

Habilite PKCE S256 e o fluxo de código, com escopos `openid profile proposals`. Configure as origens web no provedor para descoberta, troca de código e leitura das chaves quando usadas. O access token deve ter audiência `cotaflow-api`, escopo `proposals`, assinatura RS256, sujeito estável em `sub` e exatamente um papel da API no claim `role`. No Keycloak, mantenha o mapeamento de sujeito do escopo `basic`. Configure `preferred_username` no ID token para exibir o nome da conta. A API decide as permissões usando o access token. Se usar outros valores para audiência e escopo, configure o mesmo contrato no provedor, na API e nos clientes. [Configuração de clientes Keycloak](https://www.keycloak.org/securing-apps/javascript-adapter) · [Mapeamento de sujeito no Keycloak](https://www.keycloak.org/docs/26.3.5/upgrading/index.html)

## React

Defina as variáveis antes de compilar. Para imagem Docker, forneça os mesmos nomes como argumentos de build.

```powershell
$env:VITE_COTAFLOW_LOGIN_MODE = 'oidc'
$env:VITE_COTAFLOW_OIDC_AUTHORITY = 'https://id.exemplo.com/realms/cotaflow'
$env:VITE_COTAFLOW_OIDC_CLIENT_ID = 'cotaflow-react'
$env:VITE_COTAFLOW_OIDC_SCOPE = 'proposals'
$env:VITE_COTAFLOW_API_ORIGIN = 'https://api.exemplo.com'
npm.cmd --prefix frontend run build
```

Sirva o build por HTTPS e encaminhe `/auth/callback` ao `index.html` da SPA. No contêiner Nginx do projeto, defina `COTAFLOW_WEB_OIDC_ORIGIN=https://id.exemplo.com` e `COTAFLOW_WEB_API_ORIGIN=https://api.exemplo.com` em runtime. Essas origens entram no `connect-src` da política de segurança de conteúdo. Se o ingresso HTTPS servir a API na mesma origem, omita a variável de origem da API e encaminhe `/api/` diretamente do ingresso à API.

## Flutter

```powershell
Push-Location mobile
flutter build apk --dart-define=COTAFLOW_AUTH=oidc `
  --dart-define=COTAFLOW_OIDC_AUTHORITY=https://id.exemplo.com/realms/cotaflow `
  --dart-define=COTAFLOW_OIDC_CLIENT_ID=cotaflow-android `
  --dart-define=COTAFLOW_OIDC_SCOPE=proposals `
  --dart-define=COTAFLOW_API_URL=https://api.exemplo.com
Pop-Location
```

Para a prévia web, use `flutter build web --no-web-resources-cdn` e o ID público do Flutter Web nas mesmas opções. Sirva a saída por HTTPS, incluindo `auth-redirect.html` e `auth-redirect.js`. Permita que o navegador abra a janela do provedor. O Android abre o navegador do sistema e tem o esquema de callback registrado no manifesto mesclado. Uma distribuição Android real exige assinatura de release própria.

## Origens e sessão

Quando a API estiver em outra origem, configure `Security__Cors__AllowedOrigins__0`, `Security__Cors__AllowedOrigins__1` e assim por diante com as origens HTTPS dos clientes web. Use origem sem barra final. A API limita métodos e cabeçalhos de CORS. Aplicativos Android não precisam dessa configuração.

Os clientes mantêm os access tokens em memória. Entre a ida ao provedor e o retorno, o React guarda apenas os dados da transação em `sessionStorage`. O logout descarta a sessão local. O provedor mantém a própria sessão e recebe `prompt=login` na próxima entrada. A expiração e o HTTP 401 voltam à tela de login. Com HTTP 403, a sessão continua ativa.

O modo `laboratory` permanece padrão nos builds locais. Nele o login usa as contas de laboratório da API.

## Validação local

No Windows, execute com PowerShell 7, Docker Desktop, Edge, .NET, Flutter e dependências npm instaladas. Compile a API em Release antes do teste.

```powershell
dotnet build CotaFlow.slnx -c Release
pwsh -NoProfile -File scripts/test-oidc.ps1
```

O laboratório usa um Keycloak e um banco PostgreSQL descartáveis, portas HTTPS locais e uma proposta sintética. A API usa uma raiz temporária explícita para a conexão com o Keycloak e consulta a lista de revogação assinada na porta local `16446`. O navegador isolado dos testes web aceita os certificados de teste. O script remove os certificados, os usuários e os contêineres descartáveis ao terminar. O teste confirma PKCE e consultas pela API real nos dois clientes web.

No Android, use um AVD de teste depurável com Chrome e informe o identificador mostrado por `adb devices`. O script compila e instala o APK debug, usa `adb reverse` para alcançar os serviços locais e disponibiliza os certificados temporariamente no emulador. O teste controla a aba do Chrome por DevTools via ADB, exige PKCE S256 e verifica a consulta e o logout na interface do Flutter. Ao terminar, remove os certificados e redirecionamentos e restaura o ADB para o modo normal.

```powershell
pwsh -NoProfile -File scripts/test-oidc.ps1 -AndroidDevice emulator-5562
```

Use um AVD de teste iniciado com `-read-only` e porta explícita. Para um AVD gravável dedicado ao CotaFlow, passe também `-DedicatedAndroidAvd`.

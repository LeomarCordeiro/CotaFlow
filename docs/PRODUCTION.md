# Preparação para produção da API

Ative o perfil com `Security__Profile=production` e `DOTNET_ENVIRONMENT=Production`. O perfil padrão é `laboratory`, usado pelos scripts, pelo Compose e pela infraestrutura Terraform do laboratório. Defina a seleção do perfil explicitamente no ambiente de implantação e verifique-a antes de publicar o serviço.

| Configuração | Requisito |
|---|---|
| `Security__PublicHost` | Nome DNS anunciado aos clientes, sem porta. A API rejeita outro host. |
| `Security__TrustedProxy` | IP individual do proxy imediatamente anterior à API. Omita para terminar TLS diretamente no Kestrel. |
| `Security__Oidc__Authority` | Autoridade HTTPS que fornece a descoberta OIDC e as chaves públicas. |
| `Security__Oidc__Audience` | Audiência reservada à API. |
| `Security__Oidc__Scope` | Escopo exigido em `scope`, uma lista de valores separados por espaço. |
| `Security__Oidc__RootCertificatePath` | Caminho opcional para a raiz pública PEM de uma autoridade privada. Sem esse valor, a conexão usa as raízes do sistema. |
| `Storage__Provider` | `postgres`. |
| `ConnectionStrings__CotaFlow` | Credencial do papel da aplicação, `SSL Mode=VerifyFull` e CA confiável. Mantenha `Include Error Detail` e `Log Parameters` desativados. |
| `Catalog__BaseUrl` | URL HTTPS terminada em barra, com certificado confiável. |
| `ConnectionStrings__ProposalRedis` | Redis opcional com `ssl=true` e certificado válido para o servidor. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Endpoint HTTPS se o exportador OTLP estiver habilitado. Eventuais endpoints por sinal também devem usar HTTPS. |

Mantenha a API acessível apenas pelo proxy confiável ou diretamente por TLS. No proxy, preserve o host público e sobrescreva `X-Forwarded-For` e `X-Forwarded-Proto` com o endereço do cliente e o protocolo observado. A API considera um único salto e rejeita host divergente ou HTTP com 400. Configure as sondas para usar o host público e HTTPS. A resposta de `/health` expõe apenas o estado e `/health/ready` verifica o schema PostgreSQL. O perfil envia HSTS em respostas HTTPS para o host esperado.

## Identidade e autorização

O provedor emite access tokens RS256 com emissor, audiência, assinatura, expiração, sujeito de até 255 caracteres e escopo da API. Ele deve atribuir exatamente um papel da aplicação no claim `role`, com valor `Operator`, `Reviewer` ou `Auditor`. A API usa os papéis existentes em HTTP e na aplicação. A auditoria e as chaves de idempotência usam o SHA-256 do emissor, de uma quebra de linha e do sujeito. O identificador de auditoria é estável enquanto o emissor e o sujeito forem mantidos.

O endpoint de login do laboratório responde 404 nesse perfil. O React e o Flutter podem usar o [login OIDC da v1.9.0](OIDC.md). Configure origens HTTPS exatas em `Security__Cors__AllowedOrigins__0` e nos índices seguintes quando a API for acessada por navegadores em outra origem. [Validação de bearer tokens no ASP.NET Core](https://learn.microsoft.com/aspnet/core/security/authentication/configure-jwt-bearer-authentication?view=aspnetcore-10.0)

## Lista de verificação operacional

1. Configure o provedor de identidade com MFA, política de sessão adequada e atribuição de papéis revisada. Valide emissão, expiração e rotação de chaves com o provedor escolhido. A API depende da validade do token e das chaves do provedor. Trate revogação imediata como requisito separado.
2. Guarde as credenciais PostgreSQL em um gerenciador de segredos. Use contas separadas de aplicação e migração. Execute migrações antes de liberar o tráfego e teste restauração de backup em banco isolado. Registre o RPO e o RTO acordados. [Ensaio local de restauração PostgreSQL](RECOVERY.md)
3. Se usar S3 ou SNS/SQS, conceda somente as permissões necessárias à identidade de execução. O perfil exige endpoints de serviço padrão. Valide políticas de bucket, fila e DLQ antes de habilitar esses recursos. LocalStack continua disponível no laboratório.
4. Configure limites de tráfego no proxy e alertas para taxa de 401/403, latência, 5xx, falhas de dependências e backlog da outbox. Restringa o acesso à telemetria. Cruze incidentes com o `X-Trace-Id` e com a auditoria. Evite gravação de credenciais em logs, dumps e comandos.
5. Em um incidente, interrompa a emissão das credenciais comprometidas, gire os segredos e as chaves afetadas e limite o acesso aos logs que contêm dados sensíveis. Antes de reabrir o tráfego, confirme readiness e valide uma consulta autenticada e uma operação negada por papel.
6. Valide imagens por digest e analise dependências .NET e npm. O workflow aplica auditoria transitiva no restore do .NET e falha para achados altos ou críticos no npm. Faça revisão de certificados, armazenamento, limites e identidade no ambiente em que pretende operar.

O Terraform existente descreve a topologia do laboratório da v0.11.0. A ativação do perfil de produção nessa topologia exige atualizar o catálogo, o ingresso e as sondas para atender aos requisitos TLS e OIDC. [Laboratório AWS](AWS.md)

## Verificações locais

```powershell
dotnet restore CotaFlow.slnx -p:NuGetAuditMode=all
dotnet build CotaFlow.slnx -c Release --no-restore
dotnet test CotaFlow.slnx -c Release --no-build
Push-Location frontend
npm audit --audit-level=high
npm run build
npm test
Pop-Location
.\scripts\test-fullstack.ps1 -BrowserChannel msedge -VerifyOutbox -WithRedis
.\scripts\test-production-tls.ps1
```

Os testes HTTP do perfil exercitam descoberta/JWKS, assinatura, audiência, emissor, tempo de vida, escopo e papéis. Também verificam transporte e host, falta de cache, cabeçalhos e rejeição das configurações inseguras. O smoke full stack exerce o ambiente de laboratório com PostgreSQL, Redis e navegador real. No Windows, o smoke TLS usa Docker Desktop, PowerShell 7 e curl para validar certificados temporários no Kestrel e no PostgreSQL. Execute os scripts em terminais separados.

# Docker Compose e entrega da v0.6.0

## Executar no Windows

Com Docker Desktop em execução, abra o PowerShell na raiz do projeto. Gere a senha do banco na primeira execução e guarde-a no seu gerenciador de senhas para reutilizá-la com o mesmo volume. Use uma senha de laboratório hexadecimal para manter a compatibilidade com a connection string.

```powershell
.\scripts\configure-auth.ps1
$env:COTAFLOW_DB_PASSWORD = [Net.NetworkCredential]::new('', (Read-Host 'Senha hexadecimal do banco' -AsSecureString)).Password
$env:COTAFLOW_API_PORT = '15082'
docker compose up --build --wait
Invoke-RestMethod http://127.0.0.1:15082/health
Invoke-WebRequest http://127.0.0.1:15082/health/ready -UseBasicParsing
.\scripts\smoke.ps1 -BaseUrl http://127.0.0.1:15082
```

O Compose usa 5080 por padrão. O exemplo usa 15082 para facilitar a execução ao lado de uma API já iniciada no host. O PostgreSQL e o catálogo ficam na rede do Compose. O serviço `migrate` executa 0001–0003 e deve terminar com código 0 antes de a API iniciar. O [Docker Compose documenta essas condições de inicialização](https://docs.docker.com/compose/how-tos/startup-order/).

`docker compose down` encerra a pilha e preserva o volume. Para reutilizá-lo em outro terminal, recupere a mesma senha do banco em `COTAFLOW_DB_PASSWORD` e execute novamente `configure-auth.ps1`. Gerar uma nova senha local não altera a senha do banco existente.

Em um PowerShell 7 separado, o comando a seguir executa o smoke com credenciais descartáveis, reaplica as migrações ao recriar a pilha e verifica a proposta aprovada no volume persistente. O script remove o projeto temporário e seu volume ao terminar.

```powershell
pwsh -NoProfile -File scripts/test-compose.ps1
```

## GitHub Actions e entrega

O workflow `.github/workflows/ci.yml` executa em pushes e pull requests. O job .NET roda os testes da solução e os testes PostgreSQL após reaplicar as migrações. O job Compose constrói as imagens e valida a pilha em um volume temporário.

Em um push da tag `v0.6.0`, após os dois jobs passarem, o job `publish` constrói, valida e publica as imagens da API e do catálogo no GHCR com o `GITHUB_TOKEN`. A publicação requer um repositório GitHub com permissão de escrita em Packages para esse workflow. [Publicação de imagens pelo GitHub Actions](https://docs.github.com/en/actions/use-cases-and-examples/publishing-packages/publishing-docker-images)

O artefato `cotaflow-v0.6.0-compose` reúne o Compose, as migrações e as referências das imagens. Extraia o pacote em um host com Docker Compose e autentique-se no GHCR se os pacotes forem privados. Injete `COTAFLOW_DB_PASSWORD`, `Auth__SigningKeyBase64`, `Auth__OperatorPasswordHash`, `Auth__ReviewerPasswordHash` e `Auth__AuditorPasswordHash` no ambiente do host. Os valores de autenticação podem ser gerados com `configure-auth.ps1` a partir do código-fonte.

```sh
docker compose --env-file images.env up --no-build --pull always --wait
```

A execução desse comando é a etapa de implantação no ambiente de demonstração. O workflow entrega as imagens e o pacote de implantação. A API continua acessível apenas pelo loopback do host.

## Validação local

O build Release passou sem erros ou avisos. Foram aprovados 29 testes da solução e quatro testes com PostgreSQL real. No Docker Desktop, o smoke passou com autenticação, autorização, aprovação, replay e três eventos de auditoria. A proposta aprovada continuou disponível após recriar a pilha e executar novamente as migrações.

O workflow passou no `actionlint`.

## Validação da v0.6.0

Os jobs `test`, `compose` e `publish` passaram na execução do GitHub Actions que publicou as imagens do commit original `62bcc64`. O workflow da `main` usou actions com Node.js 24, sem avisos de depreciação do Node.js 20. O job de publicação comparou os digests no GHCR com as referências do pacote Compose. [Execução de publicação](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/49876472813) · [Pacote Compose](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/49876472813/artifacts/17036351815)

| Imagem publicada | Digest verificado no GHCR |
| --- | --- |
| `ghcr.io/leomarcordeiro/cotaflow-api:v0.6.0` | `sha256:41f4ebacf5afd9d298250408e139bfa6087e97a4256394657244566571eefecb` |
| `ghcr.io/leomarcordeiro/cotaflow-catalog:v0.6.0` | `sha256:b444ceb0e875d5b3d2fbfe888676a80918bc743c3c7eae0c5871437775bf6f3e` |

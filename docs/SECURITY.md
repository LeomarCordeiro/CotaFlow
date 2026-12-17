# Modelo de segurança — laboratório 0.3

Este documento descreve o perfil de laboratório. O perfil de produção da v1.8.0 tem [configuração, verificações e pré-requisitos próprios](PRODUCTION.md).

## Fluxo

1. POST /api/v1/auth/login recebe credenciais em corpo JSON. O serviço de aplicação (ILoginUseCase) usa as portas ICredentialVerifier e IAccessTokenIssuer.
2. LabCredentialVerifier verifica o hash Identity V3, com comparação fornecida pela biblioteca. Não há senha padrão.
3. JwtAccessTokenIssuer emite JWT HS256 assinado, de curta duração (15 min por padrão).
4. JwtBearer verifica assinatura, algoritmo, emissor, audiência, validade e vínculo sujeito/papel. Claims sem token aceito não são confiáveis.
5. Políticas HTTP aplicam RBAC. O caso de uso também verifica o papel, antes da leitura ou mutação.
6. O ator vem do token autenticado, não de username, role, actorId ou qualquer campo da proposta enviado pelo cliente.
7. A transição bem-sucedida gera ProposalAuditEntry. O adapter PostgreSQL faz mutation + INSERT de audit + COMMIT na mesma transação; se o INSERT falhar, nenhuma alteração é consolidada.

## Modelo de ameaças resumido

| Risco | Controle implementado | Restrição restante |
|---|---|---|
| Token adulterado, expirado ou de audiência errada | JwtBearer valida assinatura, HS256, claims e validade | Chave local compartilhada entre emissão e validação; compromisso da chave exige substituição |
| Elevação de privilégio | RBAC HTTP e aplicação; papel ligado ao sujeito fixo | Não existem permissões por recurso/tenant |
| Ataque por tentativa repetida | Limite de login por IP, erro genérico | Limitador em memória, não distribuído, sem proteção contra todos os abusos |
| Vazamento de senhas | Hash Identity V3; provisionamento interativo; não registrar senha/token | Variáveis de ambiente e memória do processo são acessíveis a administradores locais |
| Injeção SQL | Parâmetros Npgsql | Não substitui revisão e testes de entrada |
| Mudança sem evento | Transação única, unique(proposal_id, proposal_version), testes de rollback | Não prova integridade contra SQL manual/administrador |
| Vazamento de token via rede | Exemplo somente loopback | HTTPS obrigatório para implantação futura |
| Sessões comprometidas | Expiração curta | Sem revogação imediata; não usar para produção |

## Decisão arquitetural

Application declara contratos para verificação de credenciais, emissão de access token e caso de uso de login; Domain não conhece HTTP, JWT, autenticação nem Npgsql. A identidade/papel do ator é um contexto da aplicação. JwtBearer e o emissor ficam no adaptador HTTP. A porta do repositório foi deliberadamente evoluída para receber o evento junto da mutação, evitando a falsa atomicidade de duas portas gravando separadamente.

## Referências oficiais

- JWT Bearer: https://learn.microsoft.com/aspnet/core/security/authentication/configure-jwt-bearer-authentication?view=aspnetcore-10.0
- PasswordHasher: https://learn.microsoft.com/dotnet/api/microsoft.aspnetcore.identity.passwordhasher-1
- OWASP Password Storage: https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html

Não crie um protocolo de autorização próprio para ambiente real. Em produção, prefira serviço de identidade consolidado/OIDC e mantenha o backend como validador do access token.

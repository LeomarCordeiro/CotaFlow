# Anexos de propostas

O backend armazena os arquivos no S3 e os metadados no PostgreSQL. A interface desta versão é a API REST. As rotas de propostas e de auditoria de mudanças de estado continuam disponíveis com os mesmos contratos.

| Operação | Operator | Reviewer | Auditor |
| --- | --- | --- | --- |
| Enviar anexo | Sim | | |
| Listar metadados | Sim | Sim | Sim |
| Baixar conteúdo | Sim | Sim | |
| Consultar auditoria dos anexos | | | Sim |

## Rotas

As quatro rotas exigem JWT e usam o prefixo `/api/v1/proposals/{proposalId}/attachments`.

| Método e caminho relativo | Resultado |
| --- | --- |
| `POST ?fileName=relatorio.pdf` | Recebe os bytes com `Content-Type: application/pdf` e `Idempotency-Key` UUID. Retorna HTTP 201, metadados e `Location` do download |
| `GET ?page=1&size=20` | Lista os metadados dos anexos concluídos |
| `GET /{attachmentId}/content` | Envia o arquivo como download, sem cache e sem URL direta do S3 |
| `GET /audit?page=1&size=20` | Lista operações de upload e download, com ID do anexo, usuário, papel e instante |

O limite é de 5 MiB por arquivo. O nome começa com uma letra ou um número e aceita letras ASCII, números, espaços, ponto, hífen e sublinhado, com extensão `.pdf`. O backend valida o tipo declarado e a assinatura inicial PDF. A assinatura é uma validação de formato básica e o laboratório usa arquivos sintéticos. As consultas aceitam até 100 itens por página.

## Consistência e auditoria

O upload reserva um ID no PostgreSQL antes de gravar o objeto. A chave no bucket deriva dos IDs da proposta e do anexo. Filename, bytes e chave idempotente ficam vinculados à reserva. Enviar o mesmo arquivo com a mesma chave reaproveita o ID. Mudar o arquivo ou o nome nessa chave retorna HTTP 409.

O S3 recebe uma gravação condicional e um checksum SHA-256. Se o objeto já existir, a API só finaliza a reserva após confirmar que os bytes correspondem ao envio. A finalização grava metadados e auditoria de upload na mesma transação. Se essa transação falhar, a reserva permanece invisível nas consultas e pode ser retomada com a mesma chave e os mesmos bytes. Reservas abandonadas e seus eventuais objetos exigem reconciliação operacional. [Gravação condicional e checksum no S3](https://docs.aws.amazon.com/AmazonS3/latest/API/API_PutObject.html)

No download, o backend verifica o tamanho e o checksum e persiste a auditoria antes de liberar a resposta. O evento registra que a API autorizou e preparou o conteúdo. A conclusão da transferência pelo cliente depende da conexão HTTP.

## Configuração e validação local

Aplique a migração `0006` e configure um bucket privado existente com S3 Block Public Access. A API só habilita as rotas quando `Attachments__Enabled=true` e o armazenamento está em PostgreSQL. O adaptador precisa de `s3:PutObject` e `s3:GetObject` no prefixo `proposals/`. [Permissões no S3](https://docs.aws.amazon.com/AmazonS3/latest/userguide/access-policy-language-overview.html)

| API | Docker Compose |
| --- | --- |
| `Attachments__Enabled` | `COTAFLOW_ATTACHMENTS_ENABLED` |
| `Attachments__S3__Bucket` | `COTAFLOW_ATTACHMENTS_BUCKET` |
| `Attachments__S3__Region` | `COTAFLOW_ATTACHMENTS_REGION` |
| `Attachments__S3__ServiceUrl` | `COTAFLOW_ATTACHMENTS_SERVICE_URL` |

O teste abaixo cria um bucket descartável no LocalStack, usa a API com PostgreSQL real e remove o ambiente ao encerrar. O endpoint local usa credenciais sintéticas. A API usa a cadeia de credenciais do SDK quando o endpoint local está ausente.

O laboratório valida a autorização na API e a configuração da ACL do objeto. Com as políticas IAM desabilitadas no emulador, a proteção contra acesso direto depende do bucket e das políticas configuradas no ambiente AWS. [Aplicação de políticas IAM no LocalStack](https://docs.localstack.cloud/aws/developer-tools/security-testing/iam-policy-enforcement/)

```powershell
pwsh -NoProfile -File scripts/test-messaging.ps1 -IncludePostgres
```

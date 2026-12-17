# SNS/SQS na v1.3.0

A API mantém o transporte PostgreSQL por padrão. No modo `sns-sqs`, o worker publica o evento da outbox em um tópico SNS Standard. Uma assinatura com entrega raw encaminha o JSON para uma fila SQS Standard com política de redrive. A inbox e a projeção continuam no PostgreSQL. [Documentação sobre entrega raw do SNS](https://docs.aws.amazon.com/sns/latest/dg/sns-large-payload-raw-message-delivery.html)

## Entrega e recuperação

- O evento conserva o `event_id` da outbox. O publicador confirma a linha no PostgreSQL após a resposta do SNS. Uma queda entre a resposta e o commit pode publicar novamente. A rejeição ou indisponibilidade da API SNS usa as tentativas e o backoff da outbox. Ao esgotar o limite, a linha fica em `dead_at` e pode ser reativada pelo procedimento da outbox. [Recuperação da outbox](OUTBOX.md#operação-local)
- O consumidor verifica a versão e o tipo do envelope e confere seus campos com o evento de origem no PostgreSQL. A inbox deduplica por ID. A mensagem é removida do SQS após o commit. Uma nova entrega após falha de confirmação encontra a inbox registrada e pode ser confirmada novamente. Preserve a outbox e a inbox durante a janela de entrega e reprocessamento.
- Falhas de consumo deixam a mensagem na fila e aplicam backoff à visibilidade. O SQS controla o limite por `maxReceiveCount` na `RedrivePolicy` e encaminha mensagens que o excedem à DLQ. O consumidor verifica o ARN de destino antes de começar a ler a fila. Inspecione a mensagem e corrija a causa antes de reenviá-la. Uma mensagem que nunca correspondeu a um evento da outbox seguirá falhando. [DLQ do SQS](https://docs.aws.amazon.com/AWSSimpleQueueService/latest/SQSDeveloperGuide/sqs-dead-letter-queues.html) · [Reprocessamento de uma DLQ](https://docs.aws.amazon.com/AWSSimpleQueueService/latest/SQSDeveloperGuide/sqs-configure-dead-letter-queue-redrive.html)
- As etapas emitem spans `outbox.publish` e `outbox.consume`. O rótulo `transport` distingue `postgresql`, `aws_sns` e `aws_sqs` nas métricas. O worker registra novas tentativas de consumo. A confirmação de que a mensagem chegou à DLQ vem do broker.

O modo SNS/SQS entrega pelo menos uma vez e pode entregar fora de ordem. A projeção mantém a maior versão já consumida da proposta. Antes de trocar o transporte, deixe a fila do modo anterior esvaziar. Mensagens já publicadas permanecem na fila daquele modo. Se houver falhas terminais, resolva-as na outbox ou na DLQ correspondente.

## Configuração

As variáveis abaixo configuram a API diretamente. No Docker Compose, use as equivalentes com prefixo `COTAFLOW_OUTBOX_`.

| API | Docker Compose |
| --- | --- |
| `Outbox__Transport=sns-sqs` | `COTAFLOW_OUTBOX_TRANSPORT=sns-sqs` |
| `Outbox__Aws__Region` | `COTAFLOW_OUTBOX_AWS_REGION` |
| `Outbox__Aws__TopicArn` | `COTAFLOW_OUTBOX_AWS_TOPIC_ARN` |
| `Outbox__Aws__QueueUrl` | `COTAFLOW_OUTBOX_AWS_QUEUE_URL` |
| `Outbox__Aws__DeadLetterQueueArn` | `COTAFLOW_OUTBOX_AWS_DLQ_ARN` |
| `Outbox__Aws__ServiceUrl` | `COTAFLOW_OUTBOX_AWS_SERVICE_URL` |

O laboratório usa um endpoint LocalStack explícito em loopback e credenciais sintéticas. A URL da fila deve usar a mesma origem do emulador. Sem a URL do emulador, o SDK conecta aos endpoints regionais com sua resolução normal de credenciais. A opção se destina a recursos existentes. O runtime precisa de `sns:Publish` no tópico e de `sqs:GetQueueAttributes`, `sqs:ReceiveMessage`, `sqs:ChangeMessageVisibility` e `sqs:DeleteMessage` na fila de origem. [Resolução de credenciais do SDK](https://docs.aws.amazon.com/sdk-for-net/v4/developer-guide/creds-assign.html)

A política da fila deve autorizar envio do SNS com o ARN do tópico de origem. Configure a DLQ e o limite de recebimentos na fila SQS antes de iniciar o consumidor. Se também for preciso reter falhas entre SNS e SQS, associe uma DLQ à assinatura SNS. A DLQ da assinatura e a DLQ de consumo tratam etapas distintas. Esta versão valida localmente a DLQ de consumo. [DLQ de assinatura SNS](https://docs.aws.amazon.com/sns/latest/dg/sns-dead-letter-queues.html)

## Validação local

O script abaixo cria contêineres descartáveis, usa os SDKs oficiais com o endpoint do LocalStack e remove os contêineres e volumes do teste ao encerrar. A integração cria o tópico, a assinatura raw, a fila e a DLQ no emulador. Nenhuma conta AWS é necessária.

```powershell
pwsh -NoProfile -File scripts/test-messaging.ps1 -IncludePostgres
```

O teste cobre a entrega SNS → SQS → PostgreSQL, a publicação repetida, o redrive para a DLQ de um envelope sem evento de origem, a rejeição de uma DLQ divergente, a falha terminal da publicação e a seleção do transporte na API. O Compose padrão pode ser verificado com `scripts/test-fullstack.ps1 -VerifyOutbox`. [SNS no LocalStack](https://docs.localstack.cloud/aws/services/sns/) · [SQS no LocalStack](https://docs.localstack.cloud/aws/services/sqs/)

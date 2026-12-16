# Laboratório AWS da v0.11.0

O Terraform fica em [infrastructure/aws](../infrastructure/aws). O laboratório entrega a infraestrutura do backend. O frontend continua sendo servido separadamente e pode usar um proxy autorizado para a API.

```text
Cliente em rede privada → ALB HTTPS → tarefa ECS Fargate
                                         ├─ API → RDS PostgreSQL via TLS
                                         └─ Catálogo via loopback
Tarefa ECS de migração → RDS PostgreSQL via TLS
ECS → CloudWatch Logs e Secrets Manager
```

A VPC usa duas zonas. As tarefas e o ALB usam sub-redes privadas. O banco usa sub-redes isoladas. Um NAT compartilhado fornece saída HTTPS às tarefas para buscar imagens e segredos e enviar logs. O NAT e o RDS de zona única são escolhas de custo para o laboratório. NAT, ALB, RDS, snapshots, tarefas e logs podem gerar cobrança mesmo com o serviço ECS parado.

## Validar localmente

Use Terraform 1.13 ou superior na linha 1.x. Os comandos executam da raiz do repositório. O `init` baixa o provedor fixado no lockfile, com backend desativado. Os testes usam o [provedor simulado do Terraform](https://developer.hashicorp.com/terraform/language/tests/mocking) e executam somente planos em memória.

```powershell
terraform -chdir=infrastructure/aws init -backend=false -input=false
terraform -chdir=infrastructure/aws fmt -check -recursive
terraform -chdir=infrastructure/aws validate
terraform -chdir=infrastructure/aws test
```

Se estiver usando o Terraform instalado localmente em `.tools`, substitua `terraform` por `.\.tools\terraform\terraform.exe`. A suíte confere isolamento das sub-redes, HTTPS, proteção do RDS, lançamento privado sem réplicas iniciais e rejeição de CIDR irrestrito e imagem sem digest.

Na validação da v0.11.0, os três testes simulados passaram com Terraform 1.13.5 e provedor AWS 6.75.0. As imagens AWS também foram construídas localmente. Com PostgreSQL 18 descartável e um certificado de teste, as migrações foram executadas duas vezes e o readiness da API passou usando `verify-full`. A conta de aplicação pôde atualizar propostas, com criação de objetos no schema e remoção de eventos de auditoria bloqueadas.

## Pré-requisitos para uma implantação futura

- Conta AWS e região escolhidas, duas zonas disponíveis e acesso de cliente roteado até a VPC do laboratório. O ALB interno exige um nome DNS privado e certificado ACM da conta e região informadas. A pilha deixa a conexão da rede cliente e o DNS a cargo do ambiente de implantação.
- Três repositórios ECR existentes na mesma conta e região, com imagens Linux amd64 fixadas por digest. A imagem AWS da API adiciona o bundle de CA do RDS e a configuração de conexão. O catálogo usa a imagem existente do projeto. A terceira imagem empacota o cliente PostgreSQL e as migrações.
- Um segredo JSON existente no Secrets Manager usando a chave gerenciada pelo serviço. As chaves são `db_password`, `jwt_signing_key`, `operator_hash`, `reviewer_hash` e `auditor_hash`. A senha do banco precisa ter pelo menos 24 caracteres de `A–Z`, `a–z`, `0–9`, `_` e `-`. Use a ferramenta `configure-auth.ps1` para a chave e os hashes da API. O Terraform recebe apenas o ARN do segredo. A senha administrativa é gerada e armazenada pelo RDS. [Injeção de campos de segredos no ECS](https://docs.aws.amazon.com/AmazonECS/latest/developerguide/secrets-envvar-secrets-manager.html)

Na raiz do repositório, baixe o bundle público do RDS e construa os alvos de imagem:

```powershell
Invoke-WebRequest 'https://truststore.pki.rds.amazonaws.com/global/global-bundle.pem' -OutFile infrastructure/aws/container/rds-global-bundle.pem
docker build --target api -t cotaflow-api-base:local .
docker build --target catalog -t cotaflow-catalog:local .
docker build -f infrastructure/aws/Dockerfile --target api-aws --build-arg API_BASE_IMAGE=cotaflow-api-base:local -t cotaflow-api-aws:local .
docker build -f infrastructure/aws/Dockerfile --target migration -t cotaflow-migration:local .
```

Em uma entrega autorizada, publique as imagens nos repositórios ECR correspondentes e informe os digests. Os wrappers usam `verify-full` com o [bundle de CA do Amazon RDS](https://docs.aws.amazon.com/AmazonRDS/latest/UserGuide/UsingWithRDS.SSL.html). As roles de execução acessam somente os repositórios de imagem, o grupo de logs e os segredos de cada tarefa. A role de execução da API fica sem acesso ao segredo administrativo do RDS.

## Ordem de implantação, quando autorizada

1. Copie `terraform.tfvars.example` para `terraform.tfvars`, substitua os valores de exemplo e comece com `desired_count = 0`. Revise o plano na conta confirmada e use um backend de estado adequado antes de compartilhar a operação. Os arquivos de estado e os valores locais ficam fora do Git.
2. Depois de criar a infraestrutura, use os campos de `terraform output -json migration_task` em um **ECS RunTask** Fargate com plataforma Linux 1.4.0. Use a configuração de rede retornada e aguarde o código de saída zero. A tarefa aplica as migrações 0001–0003 e configura `cotaflow_app`, sem privilégios administrativos nem propriedade do schema.
3. Com a migração concluída, ajuste `desired_count = 1` e revise o novo plano. Configure o DNS privado para `internal_alb` e verifique `/health/ready` por HTTPS a partir de um cliente com rota até a VPC. Para depurar o início dos serviços, consulte os grupos `/ecs/cotaflow-lab/app` e `/ecs/cotaflow-lab/migration`.
4. Para trocar a senha do banco da aplicação, atualize o segredo, rode a tarefa de migração para atualizar a senha do papel e recrie as tarefas da aplicação. A injeção de segredos do ECS ocorre na inicialização.

O RDS tem proteção contra exclusão e cria um snapshot final quando removido de forma autorizada. Revise a retenção antes de desmontar o laboratório.

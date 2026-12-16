locals {
  runtime_secret_keys = {
    COTAFLOW_DB_PASSWORD       = "db_password"
    Auth__SigningKeyBase64     = "jwt_signing_key"
    Auth__OperatorPasswordHash = "operator_hash"
    Auth__ReviewerPasswordHash = "reviewer_hash"
    Auth__AuditorPasswordHash  = "auditor_hash"
  }
  postgres_environment = [
    { name = "PGHOST", value = aws_db_instance.lab.address },
    { name = "PGPORT", value = tostring(aws_db_instance.lab.port) },
    { name = "PGDATABASE", value = aws_db_instance.lab.db_name },
  ]
  task_settings = {
    app = {
      images  = [var.images.api, var.images.catalog]
      secrets = [var.runtime_secret_arn]
    }
    migration = {
      images  = [var.images.migration]
      secrets = [var.runtime_secret_arn, aws_db_instance.lab.master_user_secret[0].secret_arn]
    }
  }
}

resource "aws_ecs_cluster" "lab" {
  name = local.name
}

resource "aws_cloudwatch_log_group" "task" {
  for_each          = local.task_settings
  name              = "/ecs/${local.name}/${each.key}"
  retention_in_days = 7
}

resource "aws_iam_role" "execution" {
  for_each = local.task_settings
  name     = "${local.name}-${each.key}-execution"
  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Action    = "sts:AssumeRole"
      Principal = { Service = "ecs-tasks.amazonaws.com" }
    }]
  })
}

resource "aws_iam_role_policy" "execution" {
  for_each = local.task_settings
  name     = "start-task"
  role     = aws_iam_role.execution[each.key].id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Effect   = "Allow"
        Action   = ["ecr:GetAuthorizationToken"]
        Resource = "*"
      },
      {
        Effect = "Allow"
        Action = ["ecr:BatchCheckLayerAvailability", "ecr:GetDownloadUrlForLayer", "ecr:BatchGetImage"]
        Resource = [for image in distinct(each.value.images) :
          "arn:aws:ecr:${var.region}:${var.account_id}:repository/${split("@", split(".amazonaws.com/", image)[1])[0]}"
        ]
      },
      {
        Effect   = "Allow"
        Action   = ["logs:CreateLogStream", "logs:PutLogEvents"]
        Resource = "${aws_cloudwatch_log_group.task[each.key].arn}:log-stream:*"
      },
      {
        Effect   = "Allow"
        Action   = ["secretsmanager:GetSecretValue"]
        Resource = each.value.secrets
      }
    ]
  })
}

resource "aws_ecs_task_definition" "app" {
  family                   = "${local.name}-app"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = "512"
  memory                   = "1024"
  execution_role_arn       = aws_iam_role.execution["app"].arn

  container_definitions = jsonencode([
    {
      name        = "catalog"
      image       = var.images.catalog
      essential   = true
      environment = [{ name = "ASPNETCORE_HTTP_PORTS", value = "5081" }]
      healthCheck = { command = ["CMD", "curl", "-fsS", "http://127.0.0.1:5081/health"], interval = 15, timeout = 5, retries = 3, startPeriod = 30 }
      logConfiguration = { logDriver = "awslogs", options = {
        awslogs-group = aws_cloudwatch_log_group.task["app"].name, awslogs-region = var.region, awslogs-stream-prefix = "catalog"
      } }
    },
    {
      name         = "api"
      image        = var.images.api
      essential    = true
      portMappings = [{ containerPort = 8080, protocol = "tcp" }]
      dependsOn    = [{ containerName = "catalog", condition = "HEALTHY" }]
      environment = concat(local.postgres_environment, [
        { name = "ASPNETCORE_HTTP_PORTS", value = "8080" },
        { name = "Storage__Provider", value = "postgres" },
        { name = "Catalog__BaseUrl", value = "http://127.0.0.1:5081/" },
      ])
      secrets = [
        for name, key in local.runtime_secret_keys : { name = name, valueFrom = "${var.runtime_secret_arn}:${key}::" }
      ]
      healthCheck = { command = ["CMD", "curl", "-fsS", "http://127.0.0.1:8080/health/ready"], interval = 15, timeout = 5, retries = 3, startPeriod = 30 }
      logConfiguration = { logDriver = "awslogs", options = {
        awslogs-group = aws_cloudwatch_log_group.task["app"].name, awslogs-region = var.region, awslogs-stream-prefix = "api"
      } }
    }
  ])
}

resource "aws_ecs_task_definition" "migration" {
  family                   = "${local.name}-migration"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = "256"
  memory                   = "512"
  execution_role_arn       = aws_iam_role.execution["migration"].arn

  container_definitions = jsonencode([{
    name        = "migration"
    image       = var.images.migration
    essential   = true
    environment = concat(local.postgres_environment, [{ name = "PGUSER", value = aws_db_instance.lab.username }])
    secrets = [
      { name = "PGPASSWORD", valueFrom = "${aws_db_instance.lab.master_user_secret[0].secret_arn}:password::" },
      { name = "COTAFLOW_DB_PASSWORD", valueFrom = "${var.runtime_secret_arn}:db_password::" },
    ]
    logConfiguration = { logDriver = "awslogs", options = {
      awslogs-group = aws_cloudwatch_log_group.task["migration"].name, awslogs-region = var.region, awslogs-stream-prefix = "migration"
    } }
  }])
}

resource "aws_lb" "app" {
  name                       = local.name
  internal                   = true
  load_balancer_type         = "application"
  subnets                    = values(aws_subnet.app)[*].id
  security_groups            = [aws_security_group.alb.id]
  drop_invalid_header_fields = true
}

resource "aws_lb_target_group" "api" {
  name        = "${local.name}-api"
  port        = 8080
  protocol    = "HTTP"
  target_type = "ip"
  vpc_id      = aws_vpc.lab.id

  health_check {
    path    = "/health/ready"
    matcher = "200"
  }
}

resource "aws_lb_listener" "https" {
  load_balancer_arn = aws_lb.app.arn
  port              = 443
  protocol          = "HTTPS"
  certificate_arn   = var.certificate_arn
  ssl_policy        = "ELBSecurityPolicy-TLS13-1-2-2021-06"
  default_action {
    type             = "forward"
    target_group_arn = aws_lb_target_group.api.arn
  }
}

resource "aws_ecs_service" "app" {
  name             = local.name
  cluster          = aws_ecs_cluster.lab.id
  task_definition  = aws_ecs_task_definition.app.arn
  desired_count    = var.desired_count
  launch_type      = "FARGATE"
  platform_version = "1.4.0"

  network_configuration {
    subnets          = values(aws_subnet.app)[*].id
    security_groups  = [aws_security_group.tasks.id]
    assign_public_ip = false
  }

  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }

  health_check_grace_period_seconds = 60
  load_balancer {
    target_group_arn = aws_lb_target_group.api.arn
    container_name   = "api"
    container_port   = 8080
  }

  depends_on = [aws_lb_listener.https, aws_iam_role_policy.execution]
}

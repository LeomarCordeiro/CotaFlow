mock_provider "aws" {}

variables {
  account_id         = "123456789012"
  client_cidrs       = ["10.42.16.0/24"]
  certificate_arn    = "arn:aws:acm:us-east-1:123456789012:certificate/11111111-2222-4333-8444-555555555555"
  runtime_secret_arn = "arn:aws:secretsmanager:us-east-1:123456789012:secret:cotaflow/lab/runtime-AbCdEf"
  images = {
    api       = "123456789012.dkr.ecr.us-east-1.amazonaws.com/cotaflow-api@sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    catalog   = "123456789012.dkr.ecr.us-east-1.amazonaws.com/cotaflow-catalog@sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
    migration = "123456789012.dkr.ecr.us-east-1.amazonaws.com/cotaflow-migration@sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
  }
}

run "private_lab" {
  command = plan

  assert {
    condition     = length(aws_subnet.app) == 2 && length(aws_subnet.db) == 2 && length(aws_route_table.db.route) == 0
    error_message = "The application and isolated database each need two subnets, and the DB table must have no configured routes."
  }

  assert {
    condition     = aws_lb.app.internal && aws_lb_listener.https.port == 443 && aws_lb_listener.https.protocol == "HTTPS"
    error_message = "The load balancer must be internal and use HTTPS."
  }

  assert {
    condition     = aws_lb_target_group.api.health_check[0].path == "/health/ready"
    error_message = "Only tasks with a ready database schema may receive traffic."
  }

  assert {
    condition     = !aws_ecs_service.app.network_configuration[0].assign_public_ip && aws_ecs_service.app.desired_count == 0
    error_message = "Fargate must be private and start at zero tasks until migration succeeds."
  }

  assert {
    condition = (
      !aws_db_instance.lab.publicly_accessible &&
      aws_db_instance.lab.storage_encrypted &&
      aws_db_instance.lab.manage_master_user_password &&
      aws_db_instance.lab.deletion_protection
    )
    error_message = "RDS must use private networking, storage encryption, a managed master password and deletion protection."
  }
}

run "reject_unrestricted_ingress" {
  command = plan

  variables {
    client_cidrs = ["0.0.0.0/0"]
  }

  expect_failures = [var.client_cidrs]
}

run "reject_mutable_image" {
  command = plan

  variables {
    images = {
      api       = "123456789012.dkr.ecr.us-east-1.amazonaws.com/cotaflow-api:latest"
      catalog   = "123456789012.dkr.ecr.us-east-1.amazonaws.com/cotaflow-catalog@sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
      migration = "123456789012.dkr.ecr.us-east-1.amazonaws.com/cotaflow-migration@sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
    }
  }

  expect_failures = [var.images]
}

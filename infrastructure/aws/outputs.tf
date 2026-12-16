output "internal_alb" {
  value = {
    dns_name = aws_lb.app.dns_name
    zone_id  = aws_lb.app.zone_id
  }
}

output "migration_task" {
  description = "Values for an authorized one-off ECS RunTask. No credentials are included."
  value = {
    cluster         = aws_ecs_cluster.lab.name
    task_definition = aws_ecs_task_definition.migration.arn
    network_configuration = {
      awsvpcConfiguration = {
        subnets        = values(aws_subnet.app)[*].id
        securityGroups = [aws_security_group.tasks.id]
        assignPublicIp = "DISABLED"
      }
    }
  }
}

output "service_name" {
  value = aws_ecs_service.app.name
}

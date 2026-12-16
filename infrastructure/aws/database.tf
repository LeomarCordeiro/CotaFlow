resource "aws_db_subnet_group" "lab" {
  name       = local.name
  subnet_ids = values(aws_subnet.db)[*].id
}

resource "aws_db_parameter_group" "lab" {
  name   = local.name
  family = "postgres18"

  parameter {
    name  = "rds.force_ssl"
    value = "1"
  }
}

resource "aws_db_instance" "lab" {
  identifier                  = local.name
  engine                      = "postgres"
  engine_version              = "18"
  instance_class              = "db.t4g.micro"
  db_name                     = "cotaflow"
  username                    = "cotaflow_admin"
  manage_master_user_password = true
  db_subnet_group_name        = aws_db_subnet_group.lab.name
  parameter_group_name        = aws_db_parameter_group.lab.name
  vpc_security_group_ids      = [aws_security_group.db.id]
  publicly_accessible         = false
  storage_type                = "gp3"
  storage_encrypted           = true
  allocated_storage           = 20
  multi_az                    = false
  backup_retention_period     = 1
  deletion_protection         = true
  skip_final_snapshot         = false
  final_snapshot_identifier   = "${local.name}-final"
}

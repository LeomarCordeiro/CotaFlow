variable "region" {
  type    = string
  default = "us-east-1"
}

variable "account_id" {
  description = "AWS account that owns the lab and the ECR repositories."
  type        = string
  validation {
    condition     = can(regex("^[0-9]{12}$", var.account_id))
    error_message = "Provide a 12-digit AWS account ID."
  }
}

variable "availability_zones" {
  description = "Two different availability zones enabled in the selected account."
  type        = list(string)
  default     = ["us-east-1a", "us-east-1b"]
  validation {
    condition = (
      length(var.availability_zones) == 2 &&
      length(distinct(var.availability_zones)) == 2 &&
      alltrue([for az in var.availability_zones : can(regex("^${var.region}[a-z]$", az))])
    )
    error_message = "Choose two distinct availability zones in the configured region."
  }
}

variable "client_cidrs" {
  description = "Explicit IPv4 sources that may reach the internal HTTPS load balancer."
  type        = set(string)
  validation {
    condition = length(var.client_cidrs) > 0 && alltrue([
      for cidr in var.client_cidrs : can(cidrnetmask(cidr)) && try(tonumber(split("/", cidr)[1]), 0) > 0
    ])
    error_message = "Provide at least one IPv4 client CIDR with a prefix longer than /0."
  }
}

variable "certificate_arn" {
  description = "Existing ACM certificate for the private DNS name clients use."
  type        = string
  validation {
    condition     = startswith(var.certificate_arn, "arn:aws:acm:${var.region}:${var.account_id}:certificate/")
    error_message = "Use an ACM certificate from the configured account and region."
  }
}

variable "runtime_secret_arn" {
  description = "Existing Secrets Manager JSON secret with runtime credentials. Only its ARN is used by Terraform."
  type        = string
  validation {
    condition     = startswith(var.runtime_secret_arn, "arn:aws:secretsmanager:${var.region}:${var.account_id}:secret:")
    error_message = "Use a Secrets Manager secret ARN from the configured account and region."
  }
}

variable "images" {
  description = "Immutable same-account ECR references for the three containers."
  type = object({
    api       = string
    catalog   = string
    migration = string
  })
  validation {
    condition = alltrue([
      for image in values(var.images) :
      startswith(image, "${var.account_id}.dkr.ecr.${var.region}.amazonaws.com/") &&
      can(regex("@sha256:[a-f0-9]{64}$", image))
    ])
    error_message = "All images must be references pinned by SHA-256 digest in ECR in the configured region and account."
  }
}

variable "desired_count" {
  description = "Set to 1 after completing the migration task successfully."
  type        = number
  default     = 0
  validation {
    condition     = contains([0, 1], var.desired_count)
    error_message = "This lab supports 0 or 1 running task."
  }
}

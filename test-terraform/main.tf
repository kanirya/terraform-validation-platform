terraform {
  required_version = ">= 1.0"
  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 5.0"
    }
  }
}

provider "aws" {
  region     = var.region
  access_key = var.access_key
  secret_key = var.secret_key
}

# --- S3 Bucket (Free Tier) ---
resource "aws_s3_bucket" "test_bucket" {
  bucket = "tfvp-test-bucket-${random_id.suffix.hex}"
  tags = {
    Environment = var.environment
    Project     = "terraform-validation-platform"
    ManagedBy   = "terraform"
  }
}

resource "aws_s3_bucket_versioning" "test_bucket" {
  bucket = aws_s3_bucket.test_bucket.id
  versioning_configuration {
    status = "Enabled"
  }
}

# --- Random suffix for unique names ---
resource "random_id" "suffix" {
  byte_length = 4
}

# --- SQS Queue (Free Tier: 1M requests/month) ---
resource "aws_sqs_queue" "test_queue" {
  name                       = "tfvp-test-queue-first-${random_id.suffix.hex}"
  delay_seconds              = 0
  max_message_size           = 262144
  message_retention_seconds  = 86400
  visibility_timeout_seconds = 30

  tags = {
    Environment = var.environment
    Project     = "terraform-validation-platform"
  }
}

# --- DynamoDB Table (Free Tier: 25GB + 25 RCU/WCU) ---
resource "aws_dynamodb_table" "test_table" {
  name         = "tfvp-test-table-${random_id.suffix.hex}"
  billing_mode = "PAY_PER_REQUEST"
  hash_key     = "id"

  attribute {
    name = "id"
    type = "S"
  }

  tags = {
    Environment = var.environment
    Project     = "terraform-validation-platform"
  }
}

# --- SNS Topic (Free Tier: 1M publishes/month) ---
resource "aws_sns_topic" "test_topic" {
  name = "tfvp-test-topic-${random_id.suffix.hex}"
  tags = {
    Environment = var.environment
    Project     = "terraform-validation-platform"
  }
}

# --- IAM Role (Free) ---
resource "aws_iam_role" "test_role" {
  name = "tfvp-test-role-${random_id.suffix.hex}"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Action = "sts:AssumeRole"
      Effect = "Allow"
      Principal = {
        Service = "lambda.amazonaws.com"
      }
    }]
  })

  tags = {
    Environment = var.environment
    Project     = "terraform-validation-platform"
  }
}

# --- Outputs ---
output "bucket_name" {
  value = aws_s3_bucket.test_bucket.bucket
}

output "queue_url" {
  value = aws_sqs_queue.test_queue.url
}

output "table_name" {
  value = aws_dynamodb_table.test_table.name
}

output "topic_arn" {
  value = aws_sns_topic.test_topic.arn
}

output "role_arn" {
  value = aws_iam_role.test_role.arn
}

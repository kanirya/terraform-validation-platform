using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class ResourceSchemaProvider : IResourceSchemaProvider
{
    private static readonly List<ResourceSchema> _schemas;

    static ResourceSchemaProvider()
    {
        _schemas = new List<ResourceSchema>();
        _schemas.AddRange(BuildComputeSchemas());
        _schemas.AddRange(BuildStorageSchemas());
        _schemas.AddRange(BuildDatabaseSchemas());
        _schemas.AddRange(BuildNetworkingSchemas());
        _schemas.AddRange(BuildIamSchemas());
        _schemas.AddRange(BuildMessagingSchemas());
        _schemas.AddRange(BuildMonitoringSchemas());
    }

    public ResourceSchema? GetSchema(string resourceType)
    {
        return _schemas.FirstOrDefault(s => s.ResourceType == resourceType);
    }

    public List<ResourceSchema> GetAllSchemas()
    {
        return _schemas.ToList();
    }

    public List<ResourceSchema> GetSchemasByCategory(string category)
    {
        return _schemas.Where(s => s.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public List<string> GetCategories()
    {
        return _schemas.Select(s => s.Category).Distinct().ToList();
    }

    // --- Category Builder Methods ---

    private static List<ResourceSchema> BuildComputeSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_instance",
                DisplayName = "EC2 Instance",
                Category = "Compute",
                IconKey = "ec2",
                Description = "Amazon EC2 virtual server instance",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_subnet", "aws_security_group", "aws_iam_role", "aws_ebs_volume" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "ami", DisplayName = "AMI ID", Type = "string", Required = true, Placeholder = "ami-xxxxxxxxxxxxxxxxx", ValidationRegex = @"^ami-[a-f0-9]{8,17}$", Group = "General" },
                    new() { Name = "instance_type", DisplayName = "Instance Type", Type = "select", Required = true, DefaultValue = "t3.micro", Options = new List<string> { "t3.micro", "t3.small", "t3.medium", "t3.large", "t3.xlarge", "m5.large", "m5.xlarge", "c5.large" }, Group = "General" },
                    new() { Name = "key_name", DisplayName = "Key Pair Name", Type = "string", Required = false, Placeholder = "my-key-pair", Group = "General" },
                    new() { Name = "subnet_id", DisplayName = "Subnet ID", Type = "string", Required = false, IsVariable = true, Group = "Networking" },
                    new() { Name = "vpc_security_group_ids", DisplayName = "Security Group IDs", Type = "string", Required = false, IsVariable = true, Group = "Networking" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_lambda_function",
                DisplayName = "Lambda Function",
                Category = "Compute",
                IconKey = "lambda",
                Description = "AWS Lambda serverless function",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_iam_role", "aws_sqs_queue", "aws_sns_topic", "aws_dynamodb_table", "aws_s3_bucket" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "function_name", DisplayName = "Function Name", Type = "string", Required = true, Placeholder = "my-function", Group = "General" },
                    new() { Name = "runtime", DisplayName = "Runtime", Type = "select", Required = true, Options = new List<string> { "nodejs20.x", "python3.12", "java21", "dotnet8", "go1.x" }, Group = "General" },
                    new() { Name = "handler", DisplayName = "Handler", Type = "string", Required = true, Placeholder = "index.handler", Group = "General" },
                    new() { Name = "memory_size", DisplayName = "Memory Size (MB)", Type = "number", Required = false, DefaultValue = "128", Group = "Configuration" },
                    new() { Name = "timeout", DisplayName = "Timeout (seconds)", Type = "number", Required = false, DefaultValue = "3", Group = "Configuration" },
                    new() { Name = "filename", DisplayName = "Deployment Package", Type = "string", Required = false, Placeholder = "lambda.zip", Group = "Configuration" },
                    new() { Name = "environment_variables", DisplayName = "Environment Variables", Type = "tags", Required = false, Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_ecs_cluster",
                DisplayName = "ECS Cluster",
                Category = "Compute",
                IconKey = "ecs",
                Description = "Amazon ECS container cluster",
                IsContainer = false,
                AllowedEdgeTargets = new List<string>(),
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Cluster Name", Type = "string", Required = true, Placeholder = "my-cluster", Group = "General" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_ecs_service",
                DisplayName = "ECS Service",
                Category = "Compute",
                IconKey = "ecs",
                Description = "Amazon ECS service for running tasks",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_ecs_cluster", "aws_subnet", "aws_security_group", "aws_lb", "aws_iam_role" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Service Name", Type = "string", Required = true, Placeholder = "my-service", Group = "General" },
                    new() { Name = "cluster", DisplayName = "Cluster ARN", Type = "string", Required = false, IsVariable = true, Group = "General" },
                    new() { Name = "task_definition", DisplayName = "Task Definition", Type = "string", Required = false, IsVariable = true, Group = "General" },
                    new() { Name = "desired_count", DisplayName = "Desired Count", Type = "number", Required = false, DefaultValue = "1", Group = "Configuration" },
                    new() { Name = "launch_type", DisplayName = "Launch Type", Type = "select", Required = true, DefaultValue = "FARGATE", Options = new List<string> { "FARGATE", "EC2" }, Group = "Configuration" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_autoscaling_group",
                DisplayName = "Auto Scaling Group",
                Category = "Compute",
                IconKey = "autoscaling",
                Description = "AWS Auto Scaling group for EC2 instances",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_subnet", "aws_lb" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Name", Type = "string", Required = true, Placeholder = "my-asg", Group = "General" },
                    new() { Name = "min_size", DisplayName = "Minimum Size", Type = "number", Required = true, DefaultValue = "1", Group = "Scaling" },
                    new() { Name = "max_size", DisplayName = "Maximum Size", Type = "number", Required = true, DefaultValue = "3", Group = "Scaling" },
                    new() { Name = "desired_capacity", DisplayName = "Desired Capacity", Type = "number", Required = false, DefaultValue = "1", Group = "Scaling" },
                    new() { Name = "health_check_type", DisplayName = "Health Check Type", Type = "select", Required = false, DefaultValue = "EC2", Options = new List<string> { "EC2", "ELB" }, Group = "Configuration" }
                }
            }
        };
    }



    private static List<ResourceSchema> BuildStorageSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_s3_bucket",
                DisplayName = "S3 Bucket",
                Category = "Storage",
                IconKey = "s3",
                Description = "Amazon S3 object storage bucket",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_cloudfront_distribution" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "bucket", DisplayName = "Bucket Name", Type = "string", Required = true, Placeholder = "my-bucket-name", ValidationRegex = @"^[a-z0-9][a-z0-9.\-]{1,61}[a-z0-9]$", Group = "General" },
                    new() { Name = "acl", DisplayName = "Access Control", Type = "select", Required = false, DefaultValue = "private", Options = new List<string> { "private", "public-read", "public-read-write" }, Group = "Permissions" },
                    new() { Name = "versioning_enabled", DisplayName = "Versioning Enabled", Type = "bool", Required = false, DefaultValue = "true", Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_ebs_volume",
                DisplayName = "EBS Volume",
                Category = "Storage",
                IconKey = "ebs",
                Description = "Amazon EBS block storage volume",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_instance" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "availability_zone", DisplayName = "Availability Zone", Type = "string", Required = true, Placeholder = "us-east-1a", Group = "General" },
                    new() { Name = "size", DisplayName = "Size (GiB)", Type = "number", Required = false, DefaultValue = "20", Group = "Configuration" },
                    new() { Name = "type", DisplayName = "Volume Type", Type = "select", Required = false, DefaultValue = "gp3", Options = new List<string> { "gp3", "gp2", "io1", "io2", "st1", "sc1" }, Group = "Configuration" },
                    new() { Name = "encrypted", DisplayName = "Encrypted", Type = "bool", Required = false, DefaultValue = "true", Group = "Security" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_efs_file_system",
                DisplayName = "EFS File System",
                Category = "Storage",
                IconKey = "efs",
                Description = "Amazon EFS elastic file system",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_security_group", "aws_subnet" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "creation_token", DisplayName = "Creation Token", Type = "string", Required = true, Placeholder = "my-efs", Group = "General" },
                    new() { Name = "performance_mode", DisplayName = "Performance Mode", Type = "select", Required = false, DefaultValue = "generalPurpose", Options = new List<string> { "generalPurpose", "maxIO" }, Group = "Configuration" },
                    new() { Name = "throughput_mode", DisplayName = "Throughput Mode", Type = "select", Required = false, DefaultValue = "bursting", Options = new List<string> { "bursting", "provisioned", "elastic" }, Group = "Configuration" },
                    new() { Name = "encrypted", DisplayName = "Encrypted", Type = "bool", Required = false, DefaultValue = "true", Group = "Security" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            }
        };
    }


    private static List<ResourceSchema> BuildDatabaseSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_db_instance",
                DisplayName = "RDS Instance",
                Category = "Database",
                IconKey = "rds",
                Description = "Amazon RDS managed relational database instance",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_subnet", "aws_security_group" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "identifier", DisplayName = "DB Identifier", Type = "string", Required = true, Placeholder = "my-database", Group = "General" },
                    new() { Name = "engine", DisplayName = "Engine", Type = "select", Required = true, Options = new List<string> { "postgres", "mysql", "mariadb", "oracle-ee", "sqlserver-ee" }, Group = "General" },
                    new() { Name = "engine_version", DisplayName = "Engine Version", Type = "string", Required = false, Placeholder = "15.4", Group = "General" },
                    new() { Name = "instance_class", DisplayName = "Instance Class", Type = "select", Required = true, DefaultValue = "db.t3.micro", Options = new List<string> { "db.t3.micro", "db.t3.small", "db.t3.medium", "db.r5.large", "db.r5.xlarge" }, Group = "Configuration" },
                    new() { Name = "allocated_storage", DisplayName = "Allocated Storage (GiB)", Type = "number", Required = false, DefaultValue = "20", Group = "Configuration" },
                    new() { Name = "db_name", DisplayName = "Database Name", Type = "string", Required = false, Placeholder = "mydb", Group = "Configuration" },
                    new() { Name = "username", DisplayName = "Master Username", Type = "string", Required = true, Placeholder = "admin", Group = "Authentication" },
                    new() { Name = "password", DisplayName = "Master Password", Type = "string", Required = true, Sensitive = true, Description = "Master password; extracted into a sensitive variable, never stored or emitted as a literal", Group = "Authentication" },
                    new() { Name = "multi_az", DisplayName = "Multi-AZ Deployment", Type = "bool", Required = false, DefaultValue = "false", Group = "Availability" },
                    new() { Name = "publicly_accessible", DisplayName = "Publicly Accessible", Type = "bool", Required = false, DefaultValue = "false", Group = "Networking" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_dynamodb_table",
                DisplayName = "DynamoDB Table",
                Category = "Database",
                IconKey = "dynamodb",
                Description = "Amazon DynamoDB NoSQL database table",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_iam_role" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Table Name", Type = "string", Required = true, Placeholder = "my-table", Group = "General" },
                    new() { Name = "billing_mode", DisplayName = "Billing Mode", Type = "select", Required = false, DefaultValue = "PAY_PER_REQUEST", Options = new List<string> { "PAY_PER_REQUEST", "PROVISIONED" }, Group = "Configuration" },
                    new() { Name = "hash_key", DisplayName = "Partition Key", Type = "string", Required = true, Placeholder = "id", Group = "Schema" },
                    new() { Name = "range_key", DisplayName = "Sort Key", Type = "string", Required = false, Placeholder = "timestamp", Group = "Schema" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_elasticache_cluster",
                DisplayName = "ElastiCache Cluster",
                Category = "Database",
                IconKey = "elasticache",
                Description = "Amazon ElastiCache in-memory data store cluster",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_subnet", "aws_security_group" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "cluster_id", DisplayName = "Cluster ID", Type = "string", Required = true, Placeholder = "my-cache", Group = "General" },
                    new() { Name = "engine", DisplayName = "Engine", Type = "select", Required = true, Options = new List<string> { "redis", "memcached" }, Group = "General" },
                    new() { Name = "node_type", DisplayName = "Node Type", Type = "select", Required = true, DefaultValue = "cache.t3.micro", Options = new List<string> { "cache.t3.micro", "cache.t3.small", "cache.t3.medium", "cache.r5.large" }, Group = "Configuration" },
                    new() { Name = "num_cache_nodes", DisplayName = "Number of Nodes", Type = "number", Required = false, DefaultValue = "1", Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            }
        };
    }


    private static List<ResourceSchema> BuildNetworkingSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_vpc",
                DisplayName = "VPC",
                Category = "Networking",
                IconKey = "vpc",
                Description = "Amazon Virtual Private Cloud network",
                IsContainer = true,
                AllowedEdgeTargets = new List<string>(),
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "cidr_block", DisplayName = "CIDR Block", Type = "string", Required = true, DefaultValue = "10.0.0.0/16", Placeholder = "10.0.0.0/16", ValidationRegex = @"^\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}/\d{1,2}$", Group = "General" },
                    new() { Name = "enable_dns_support", DisplayName = "Enable DNS Support", Type = "bool", Required = false, DefaultValue = "true", Group = "DNS" },
                    new() { Name = "enable_dns_hostnames", DisplayName = "Enable DNS Hostnames", Type = "bool", Required = false, DefaultValue = "true", Group = "DNS" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_subnet",
                DisplayName = "Subnet",
                Category = "Networking",
                IconKey = "subnet",
                Description = "VPC subnet for resource placement",
                IsContainer = true,
                AllowedEdgeTargets = new List<string> { "aws_vpc", "aws_route_table" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "cidr_block", DisplayName = "CIDR Block", Type = "string", Required = true, Placeholder = "10.0.1.0/24", ValidationRegex = @"^\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}/\d{1,2}$", Group = "General" },
                    new() { Name = "availability_zone", DisplayName = "Availability Zone", Type = "select", Required = false, Options = new List<string> { "us-east-1a", "us-east-1b", "us-east-1c", "us-west-2a", "us-west-2b" }, Group = "General" },
                    new() { Name = "map_public_ip_on_launch", DisplayName = "Map Public IP on Launch", Type = "bool", Required = false, DefaultValue = "false", Group = "Networking" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_security_group",
                DisplayName = "Security Group",
                Category = "Networking",
                IconKey = "security-group",
                Description = "VPC security group for network access control",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_vpc" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Name", Type = "string", Required = true, Placeholder = "my-sg", Group = "General" },
                    new() { Name = "description", DisplayName = "Description", Type = "string", Required = false, Placeholder = "Security group description", Group = "General" },
                    new() { Name = "ingress_rules", DisplayName = "Ingress Rules", Type = "list", Required = false, Description = "Inbound traffic rules", Group = "Rules" },
                    new() { Name = "egress_rules", DisplayName = "Egress Rules", Type = "list", Required = false, Description = "Outbound traffic rules", Group = "Rules" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_internet_gateway",
                DisplayName = "Internet Gateway",
                Category = "Networking",
                IconKey = "internet-gateway",
                Description = "VPC Internet Gateway for public internet access",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_vpc" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_nat_gateway",
                DisplayName = "NAT Gateway",
                Category = "Networking",
                IconKey = "nat-gateway",
                Description = "Managed NAT Gateway for private subnet internet access",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_subnet", "aws_internet_gateway" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "allocation_id", DisplayName = "Elastic IP Allocation ID", Type = "string", Required = false, IsVariable = true, Group = "General" },
                    new() { Name = "subnet_id", DisplayName = "Subnet ID", Type = "string", Required = false, IsVariable = true, Group = "General" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_route_table",
                DisplayName = "Route Table",
                Category = "Networking",
                IconKey = "route-table",
                Description = "VPC route table for network traffic routing",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_vpc", "aws_internet_gateway", "aws_nat_gateway" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_lb",
                DisplayName = "Load Balancer",
                Category = "Networking",
                IconKey = "elb",
                Description = "Application or Network Load Balancer",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_subnet", "aws_security_group", "aws_instance", "aws_ecs_service" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Name", Type = "string", Required = true, Placeholder = "my-alb", Group = "General" },
                    new() { Name = "internal", DisplayName = "Internal", Type = "bool", Required = false, DefaultValue = "false", Group = "Configuration" },
                    new() { Name = "load_balancer_type", DisplayName = "Type", Type = "select", Required = true, DefaultValue = "application", Options = new List<string> { "application", "network" }, Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_cloudfront_distribution",
                DisplayName = "CloudFront Distribution",
                Category = "Networking",
                IconKey = "cloudfront",
                Description = "Amazon CloudFront CDN distribution",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_s3_bucket", "aws_lb" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "enabled", DisplayName = "Enabled", Type = "bool", Required = false, DefaultValue = "true", Group = "General" },
                    new() { Name = "default_root_object", DisplayName = "Default Root Object", Type = "string", Required = false, DefaultValue = "index.html", Placeholder = "index.html", Group = "Configuration" },
                    new() { Name = "price_class", DisplayName = "Price Class", Type = "select", Required = false, DefaultValue = "PriceClass_All", Options = new List<string> { "PriceClass_All", "PriceClass_200", "PriceClass_100" }, Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            }
        };
    }


    private static List<ResourceSchema> BuildIamSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_iam_role",
                DisplayName = "IAM Role",
                Category = "IAM",
                IconKey = "iam-role",
                Description = "AWS IAM role for service permissions",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_iam_policy" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Role Name", Type = "string", Required = true, Placeholder = "my-role", Group = "General" },
                    new() { Name = "description", DisplayName = "Description", Type = "string", Required = false, Placeholder = "Role description", Group = "General" },
                    new() { Name = "assume_role_policy", DisplayName = "Assume Role Policy", Type = "string", Required = false, IsVariable = true, Description = "Auto-generated trust policy", Group = "Policy" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_iam_policy",
                DisplayName = "IAM Policy",
                Category = "IAM",
                IconKey = "iam-policy",
                Description = "AWS IAM policy for access control",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_iam_role" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Policy Name", Type = "string", Required = true, Placeholder = "my-policy", Group = "General" },
                    new() { Name = "description", DisplayName = "Description", Type = "string", Required = false, Placeholder = "Policy description", Group = "General" },
                    new() { Name = "policy_document", DisplayName = "Policy Document", Type = "string", Required = false, IsVariable = true, Description = "Auto-generated policy JSON", Group = "Policy" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            }
        };
    }


    private static List<ResourceSchema> BuildMessagingSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_sqs_queue",
                DisplayName = "SQS Queue",
                Category = "Messaging",
                IconKey = "sqs",
                Description = "Amazon SQS message queue",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_sns_topic", "aws_lambda_function" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Queue Name", Type = "string", Required = true, Placeholder = "my-queue", Group = "General" },
                    new() { Name = "delay_seconds", DisplayName = "Delay Seconds", Type = "number", Required = false, DefaultValue = "0", Group = "Configuration" },
                    new() { Name = "max_message_size", DisplayName = "Max Message Size (bytes)", Type = "number", Required = false, DefaultValue = "262144", Group = "Configuration" },
                    new() { Name = "message_retention_seconds", DisplayName = "Message Retention (seconds)", Type = "number", Required = false, DefaultValue = "345600", Group = "Configuration" },
                    new() { Name = "visibility_timeout_seconds", DisplayName = "Visibility Timeout (seconds)", Type = "number", Required = false, DefaultValue = "30", Group = "Configuration" },
                    new() { Name = "fifo_queue", DisplayName = "FIFO Queue", Type = "bool", Required = false, DefaultValue = "false", Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_sns_topic",
                DisplayName = "SNS Topic",
                Category = "Messaging",
                IconKey = "sns",
                Description = "Amazon SNS notification topic",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_sqs_queue", "aws_lambda_function" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Topic Name", Type = "string", Required = true, Placeholder = "my-topic", Group = "General" },
                    new() { Name = "display_name", DisplayName = "Display Name", Type = "string", Required = false, Placeholder = "My Topic", Group = "General" },
                    new() { Name = "fifo_topic", DisplayName = "FIFO Topic", Type = "bool", Required = false, DefaultValue = "false", Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            },
            new ResourceSchema
            {
                ResourceType = "aws_cloudwatch_event_rule",
                DisplayName = "EventBridge Rule",
                Category = "Messaging",
                IconKey = "eventbridge",
                Description = "Amazon EventBridge (CloudWatch Events) rule",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_lambda_function", "aws_sqs_queue", "aws_sns_topic", "aws_ecs_cluster" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Rule Name", Type = "string", Required = true, Placeholder = "my-rule", Group = "General" },
                    new() { Name = "description", DisplayName = "Description", Type = "string", Required = false, Placeholder = "Rule description", Group = "General" },
                    new() { Name = "schedule_expression", DisplayName = "Schedule Expression", Type = "string", Required = false, Placeholder = "rate(5 minutes)", Description = "Cron or rate expression", Group = "Trigger" },
                    new() { Name = "event_pattern", DisplayName = "Event Pattern", Type = "string", Required = false, Placeholder = "{}", Description = "JSON event pattern", Group = "Trigger" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            }
        };
    }


    private static List<ResourceSchema> BuildMonitoringSchemas()
    {
        return new List<ResourceSchema>
        {
            new ResourceSchema
            {
                ResourceType = "aws_cloudwatch_log_group",
                DisplayName = "CloudWatch Log Group",
                Category = "Monitoring",
                IconKey = "cloudwatch",
                Description = "Amazon CloudWatch Logs log group",
                IsContainer = false,
                AllowedEdgeTargets = new List<string> { "aws_lambda_function", "aws_ecs_service" },
                Properties = new List<ResourcePropertySchema>
                {
                    new() { Name = "name", DisplayName = "Log Group Name", Type = "string", Required = true, Placeholder = "/aws/lambda/my-function", Group = "General" },
                    new() { Name = "retention_in_days", DisplayName = "Retention (days)", Type = "select", Required = false, DefaultValue = "30", Options = new List<string> { "1", "3", "5", "7", "14", "30", "60", "90", "120", "150", "180", "365", "0" }, Description = "0 means never expire", Group = "Configuration" },
                    new() { Name = "tags", DisplayName = "Tags", Type = "tags", Required = false, Group = "Tags" }
                }
            }
        };
    }
}

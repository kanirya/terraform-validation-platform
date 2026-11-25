// .NET Aspire AppHost for local development orchestration
// Orchestrates: PostgreSQL, Redis, LocalStack, and the API backend

var builder = DistributedApplication.CreateBuilder(args);

// Infrastructure resources
var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("terraform-validation-pgdata");

var redis = builder.AddRedis("redis")
    .WithDataVolume("terraform-validation-redis");

// LocalStack for AWS service emulation
var localstack = builder.AddContainer("localstack", "localstack/localstack", "latest")
    .WithEndpoint(port: 4566, targetPort: 4566, name: "gateway", scheme: "http")
    .WithEnvironment("SERVICES", "s3,dynamodb,sts,secretsmanager")
    .WithEnvironment("DEFAULT_REGION", "us-east-1")
    .WithVolume("terraform-validation-localstack", "/var/lib/localstack");

// Database
var db = postgres.AddDatabase("platformdb");

// Backend API
var api = builder.AddProject<Projects.TerraformValidation_Api>("api")
    .WithReference(db)
    .WithReference(redis)
    .WithEnvironment("Platform__LocalStack__Endpoint", localstack.GetEndpoint("gateway"))
    .WithEnvironment("Platform__FeatureFlags__EnableLocalstack", "true");

builder.Build().Run();

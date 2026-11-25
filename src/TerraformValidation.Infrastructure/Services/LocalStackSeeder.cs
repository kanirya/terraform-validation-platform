using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.S3;
using Amazon.S3.Model;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TerraformValidation.Application.Configuration;

namespace TerraformValidation.Infrastructure.Services;

public class LocalStackSeeder : IHostedService
{
    private readonly PlatformConfig _config;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<LocalStackSeeder> _logger;
    private readonly IAmazonS3 _s3;
    private readonly IAmazonDynamoDB _dynamoDb;

    public LocalStackSeeder(
        IOptions<PlatformConfig> config,
        IOptions<FeatureFlagsConfig> featureFlags,
        IHostEnvironment environment,
        ILogger<LocalStackSeeder> logger,
        IAmazonS3 s3,
        IAmazonDynamoDB dynamoDb)
    {
        _config = config.Value;
        _featureFlags = featureFlags.Value;
        _environment = environment;
        _logger = logger;
        _s3 = s3;
        _dynamoDb = dynamoDb;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_featureFlags.EnableLocalstack || !_environment.IsDevelopment())
        {
            _logger.LogInformation("LocalStack seeding skipped (EnableLocalstack={Enabled}, Environment={Env})",
                _featureFlags.EnableLocalstack, _environment.EnvironmentName);
            return;
        }

        _logger.LogInformation("Seeding LocalStack resources...");

        await SeedS3BucketsAsync(cancellationToken);
        await SeedDynamoDbTablesAsync(cancellationToken);

        _logger.LogInformation("LocalStack seeding complete");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedS3BucketsAsync(CancellationToken ct)
    {
        var buckets = new List<string> { "terraform-validation-artifacts" };

        foreach (var env in _config.Environments)
        {
            var bucket = env.Value.Backend.Bucket;
            if (!string.IsNullOrWhiteSpace(bucket))
                buckets.Add(bucket);
        }

        foreach (var bucket in buckets.Distinct())
        {
            try
            {
                await _s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                _logger.LogInformation("Created S3 bucket: {Bucket}", bucket);
            }
            catch (AmazonS3Exception ex) when (ex.ErrorCode == "BucketAlreadyOwnedByYou" ||
                                                 ex.ErrorCode == "BucketAlreadyExists")
            {
                _logger.LogDebug("S3 bucket already exists: {Bucket}", bucket);
            }
        }
    }

    private async Task SeedDynamoDbTablesAsync(CancellationToken ct)
    {
        var tables = new List<string>();

        foreach (var env in _config.Environments)
        {
            var table = env.Value.Backend.DynamodbTable;
            if (!string.IsNullOrWhiteSpace(table))
                tables.Add(table);
        }

        foreach (var table in tables.Distinct())
        {
            try
            {
                await _dynamoDb.CreateTableAsync(new CreateTableRequest
                {
                    TableName = table,
                    KeySchema = new List<KeySchemaElement>
                    {
                        new KeySchemaElement("LockID", KeyType.HASH)
                    },
                    AttributeDefinitions = new List<AttributeDefinition>
                    {
                        new AttributeDefinition("LockID", ScalarAttributeType.S)
                    },
                    BillingMode = BillingMode.PAY_PER_REQUEST
                }, ct);
                _logger.LogInformation("Created DynamoDB table: {Table}", table);
            }
            catch (ResourceInUseException)
            {
                _logger.LogDebug("DynamoDB table already exists: {Table}", table);
            }
        }
    }
}

using Amazon.DynamoDBv2;
using Amazon.EC2;
using Amazon.IdentityManagement;
using Amazon.CloudWatch;
using Amazon.CloudWatchLogs;
using Amazon.KeyManagementService;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.SecurityToken;
using Amazon.SecretsManager;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;

namespace TerraformValidation.Infrastructure.Aws;

public class AwsClientFactory
{
    private readonly PlatformConfig _config;

    public AwsClientFactory(IOptions<PlatformConfig> config)
    {
        _config = config.Value;
    }

    private AWSCredentials GetCredentials() =>
        _config.FeatureFlags.EnableLocalstack
            ? new BasicAWSCredentials("test", "test")
            : FallbackCredentialsFactory.GetCredentials();

    private T ConfigureClient<T>(T config) where T : ClientConfig
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            config.ServiceURL = _config.LocalStack.Endpoint;
            config.AuthenticationRegion = _config.LocalStack.Region;
        }
        return config;
    }

    public IAmazonS3 CreateS3Client()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var s3Config = new AmazonS3Config
            {
                ServiceURL = _config.LocalStack.Endpoint,
                ForcePathStyle = true,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonS3Client(new BasicAWSCredentials("test", "test"), s3Config);
        }
        return new AmazonS3Client();
    }

    public IAmazonDynamoDB CreateDynamoDbClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var dynamoConfig = new AmazonDynamoDBConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonDynamoDBClient(new BasicAWSCredentials("test", "test"), dynamoConfig);
        }
        return new AmazonDynamoDBClient();
    }

    public IAmazonSecurityTokenService CreateStsClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var stsConfig = new AmazonSecurityTokenServiceConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonSecurityTokenServiceClient(new BasicAWSCredentials("test", "test"), stsConfig);
        }
        return new AmazonSecurityTokenServiceClient();
    }

    public IAmazonSecretsManager CreateSecretsManagerClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var smConfig = new AmazonSecretsManagerConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonSecretsManagerClient(new BasicAWSCredentials("test", "test"), smConfig);
        }
        return new AmazonSecretsManagerClient();
    }

    public IAmazonEC2 CreateEc2Client()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var ec2Config = new AmazonEC2Config
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonEC2Client(new BasicAWSCredentials("test", "test"), ec2Config);
        }
        return new AmazonEC2Client();
    }

    public IAmazonIdentityManagementService CreateIamClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var iamConfig = new AmazonIdentityManagementServiceConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonIdentityManagementServiceClient(new BasicAWSCredentials("test", "test"), iamConfig);
        }
        return new AmazonIdentityManagementServiceClient();
    }

    public IAmazonCloudWatch CreateCloudWatchClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var cwConfig = new AmazonCloudWatchConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonCloudWatchClient(new BasicAWSCredentials("test", "test"), cwConfig);
        }
        return new AmazonCloudWatchClient();
    }

    public IAmazonKeyManagementService CreateKmsClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var kmsConfig = new AmazonKeyManagementServiceConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonKeyManagementServiceClient(new BasicAWSCredentials("test", "test"), kmsConfig);
        }
        return new AmazonKeyManagementServiceClient();
    }

    public IAmazonCloudWatchLogs CreateCloudWatchLogsClient()
    {
        if (_config.FeatureFlags.EnableLocalstack)
        {
            var cwlConfig = new AmazonCloudWatchLogsConfig
            {
                ServiceURL = _config.LocalStack.Endpoint,
                AuthenticationRegion = _config.LocalStack.Region
            };
            return new AmazonCloudWatchLogsClient(new BasicAWSCredentials("test", "test"), cwlConfig);
        }
        return new AmazonCloudWatchLogsClient();
    }
}

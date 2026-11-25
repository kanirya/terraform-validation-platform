namespace TerraformValidation.Application.Configuration;

public class PlatformConfig
{
    public Dictionary<string, EnvironmentConfig> Environments { get; set; } = new();
    public FeatureFlagsConfig FeatureFlags { get; set; } = new();
    public ExecutionConfig Execution { get; set; } = new();
    public CostEstimationConfig CostEstimation { get; set; } = new();
    public LocalStackConfig LocalStack { get; set; } = new();
    public SecurityConfig Security { get; set; } = new();
    public Dictionary<string, AwsAccountConfig> AwsAccounts { get; set; } = new();
    public RateLimitingConfig RateLimiting { get; set; } = new();
    public CachingConfig Caching { get; set; } = new();
    public WebhookRetryConfig Webhooks { get; set; } = new();
    public WorkerConfig Workers { get; set; } = new();
    public ArtifactStorageConfig ArtifactStorage { get; set; } = new();
    public ObservabilityConfig Observability { get; set; } = new();
}

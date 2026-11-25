namespace TerraformValidation.Application.Configuration;

public class ExecutionConfig
{
    public int DefaultTimeoutMs { get; set; } = 300_000;
    public RetryPolicyConfig Retry { get; set; } = new();
    public ConcurrencyConfig Concurrency { get; set; } = new();
}

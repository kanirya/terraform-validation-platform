namespace TerraformValidation.Application.Configuration;

public class RetryPolicyConfig
{
    public int MaxAttempts { get; set; } = 3;
    public List<string> RetryableStages { get; set; } = new();
    public int BackoffMs { get; set; } = 1000;
}

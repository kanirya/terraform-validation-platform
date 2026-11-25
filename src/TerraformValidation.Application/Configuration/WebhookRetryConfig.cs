namespace TerraformValidation.Application.Configuration;

public class WebhookRetryConfig
{
    public int MaxAttempts { get; set; } = 5;
    public int InitialDelayMs { get; set; } = 1000;
    public int MaxDelayMs { get; set; } = 60_000;
    public double BackoffMultiplier { get; set; } = 2.0;
}

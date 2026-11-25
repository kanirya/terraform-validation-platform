namespace TerraformValidation.Application.Configuration;

public class RateLimitingConfig
{
    public RateLimitWindow PerUser { get; set; } = new();
    public RateLimitWindow PerIp { get; set; } = new();
}

namespace TerraformValidation.Application.Configuration;

public class RateLimitWindow
{
    public int MaxRequests { get; set; } = 100;
    public int WindowMs { get; set; } = 60_000;
}

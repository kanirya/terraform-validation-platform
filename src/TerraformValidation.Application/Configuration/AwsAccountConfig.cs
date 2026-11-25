namespace TerraformValidation.Application.Configuration;

public class AwsAccountConfig
{
    public string AwsAccountId { get; set; } = string.Empty;
    public string RoleArn { get; set; } = string.Empty;
    public string? ExternalId { get; set; }
    public int SessionDurationSeconds { get; set; } = 3600;
}

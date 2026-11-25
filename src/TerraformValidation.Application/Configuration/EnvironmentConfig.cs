namespace TerraformValidation.Application.Configuration;

public class EnvironmentConfig
{
    public string Name { get; set; } = string.Empty;
    public string TfvarsPath { get; set; } = string.Empty;
    public BackendConfig Backend { get; set; } = new();
    public string AwsAccountId { get; set; } = string.Empty;
    public string RoleArn { get; set; } = string.Empty;
    public Dictionary<string, string> ProviderOverrides { get; set; } = new();
    public List<string> AllowedInstanceTypes { get; set; } = new();
    public List<string> MandatoryTags { get; set; } = new();
    public List<string> AllowedRegions { get; set; } = new();
}

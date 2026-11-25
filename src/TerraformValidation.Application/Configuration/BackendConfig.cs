namespace TerraformValidation.Application.Configuration;

public class BackendConfig
{
    public string Bucket { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Region { get; set; } = "us-east-1";
    public string DynamodbTable { get; set; } = string.Empty;
}

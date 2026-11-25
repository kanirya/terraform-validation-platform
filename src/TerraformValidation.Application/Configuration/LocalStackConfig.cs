namespace TerraformValidation.Application.Configuration;

public class LocalStackConfig
{
    public string Endpoint { get; set; } = "http://localhost:4566";
    public string Region { get; set; } = "us-east-1";
}

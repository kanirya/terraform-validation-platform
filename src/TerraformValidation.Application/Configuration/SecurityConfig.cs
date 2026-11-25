namespace TerraformValidation.Application.Configuration;

public class SecurityConfig
{
    public string SecretsBackend { get; set; } = "environment";
    public List<string> SensitivePatterns { get; set; } = new();
}

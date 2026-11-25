namespace TerraformValidation.Application.Configuration;

public class ConcurrencyConfig
{
    public int GlobalLimit { get; set; } = 5;
    public Dictionary<string, int> PerEnvironment { get; set; } = new();
}

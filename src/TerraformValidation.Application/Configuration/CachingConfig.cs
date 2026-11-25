namespace TerraformValidation.Application.Configuration;

public class CachingConfig
{
    public bool Enabled { get; set; } = true;
    public int DefaultTtlSeconds { get; set; } = 3600;
    public int MaxEntries { get; set; } = 1000;
}

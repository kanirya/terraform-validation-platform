using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class TerraformConfiguration
{
    [JsonPropertyName("provider_config")]
    public Dictionary<string, ProviderConfigEntry> ProviderConfig { get; set; } = new();

    [JsonPropertyName("root_module")]
    public ConfigRootModule RootModule { get; set; } = null!;
}

public class ProviderConfigEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = null!;

    [JsonPropertyName("version_constraint")]
    public string? VersionConstraint { get; set; }
}

public class ConfigRootModule
{
    [JsonPropertyName("resources")]
    public List<TerraformConfigResource> Resources { get; set; } = new();
}

public class TerraformConfigResource
{
    [JsonPropertyName("address")]
    public string Address { get; set; } = null!;

    [JsonPropertyName("type")]
    public string Type { get; set; } = null!;

    [JsonPropertyName("name")]
    public string Name { get; set; } = null!;

    [JsonPropertyName("provider_config_key")]
    public string ProviderConfigKey { get; set; } = null!;
}

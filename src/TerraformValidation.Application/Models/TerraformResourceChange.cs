using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class TerraformResourceChange
{
    [JsonPropertyName("address")]
    public string Address { get; set; } = null!;

    [JsonPropertyName("type")]
    public string Type { get; set; } = null!;

    [JsonPropertyName("name")]
    public string Name { get; set; } = null!;

    [JsonPropertyName("provider_name")]
    public string ProviderName { get; set; } = null!;

    [JsonPropertyName("change")]
    public ChangeDetail Change { get; set; } = null!;
}

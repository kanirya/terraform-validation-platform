using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class ChildModule
{
    [JsonPropertyName("resources")]
    public List<TerraformResource> Resources { get; set; } = new();
}

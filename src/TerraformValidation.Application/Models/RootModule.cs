using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class RootModule
{
    [JsonPropertyName("resources")]
    public List<TerraformResource> Resources { get; set; } = new();

    [JsonPropertyName("child_modules")]
    public List<ChildModule>? ChildModules { get; set; }
}

using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class PlannedValues
{
    [JsonPropertyName("root_module")]
    public RootModule RootModule { get; set; } = null!;
}

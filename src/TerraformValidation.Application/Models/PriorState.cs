using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class PriorState
{
    [JsonPropertyName("values")]
    public PriorStateValues Values { get; set; } = null!;
}

public class PriorStateValues
{
    [JsonPropertyName("root_module")]
    public RootModule RootModule { get; set; } = null!;
}

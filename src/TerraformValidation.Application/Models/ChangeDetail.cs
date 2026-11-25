using System.Text.Json;
using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class ChangeDetail
{
    [JsonPropertyName("actions")]
    public List<string> Actions { get; set; } = new();

    [JsonPropertyName("before")]
    public JsonElement? Before { get; set; }

    [JsonPropertyName("after")]
    public JsonElement? After { get; set; }

    [JsonPropertyName("after_unknown")]
    public JsonElement? AfterUnknown { get; set; }
}

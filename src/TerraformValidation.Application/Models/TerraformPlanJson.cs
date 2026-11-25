using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class TerraformPlanJson
{
    [JsonPropertyName("format_version")]
    public string FormatVersion { get; set; } = null!;

    [JsonPropertyName("terraform_version")]
    public string TerraformVersion { get; set; } = null!;

    [JsonPropertyName("planned_values")]
    public PlannedValues PlannedValues { get; set; } = null!;

    [JsonPropertyName("resource_changes")]
    public List<TerraformResourceChange> ResourceChanges { get; set; } = new();

    [JsonPropertyName("prior_state")]
    public PriorState? PriorState { get; set; }

    [JsonPropertyName("configuration")]
    public TerraformConfiguration Configuration { get; set; } = null!;
}

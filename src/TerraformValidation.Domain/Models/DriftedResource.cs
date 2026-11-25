namespace TerraformValidation.Domain.Models;

public record DriftedResource(
    string Address,
    string ResourceType,
    string DriftType,
    Dictionary<string, object>? StateAttributes,
    Dictionary<string, object>? ActualAttributes,
    List<string> DriftedFields);

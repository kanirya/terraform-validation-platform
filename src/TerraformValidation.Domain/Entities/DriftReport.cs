namespace TerraformValidation.Domain.Entities;

public class DriftReport
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Status { get; set; } = null!; // "drifted", "clean", "error"
    public int TotalResources { get; set; }
    public int DriftCount { get; set; }
    public string? DriftedResourcesJson { get; set; } // JSON array of {address, changeType, details}
    public DateTime DetectedAt { get; set; }
    public string? ErrorMessage { get; set; }
}

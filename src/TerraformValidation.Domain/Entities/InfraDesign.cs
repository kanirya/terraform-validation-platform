namespace TerraformValidation.Domain.Entities;

public class InfraDesign
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid CreatedBy { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public string CanvasJson { get; set; } = "{}";
    public string? ThumbnailUrl { get; set; }
    public string Status { get; set; } = "draft"; // draft, validated, exported
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<DesignNode> Nodes { get; set; } = new();
    public List<DesignEdge> Edges { get; set; } = new();
}

namespace TerraformValidation.Domain.Entities;

public class DesignEdge
{
    public Guid Id { get; set; }
    public Guid DesignId { get; set; }
    public Guid SourceNodeId { get; set; }
    public Guid TargetNodeId { get; set; }
    public string EdgeType { get; set; } = "reference"; // reference, network, iam, data_flow
    public string? Label { get; set; }
    public string? ConfigJson { get; set; } // Edge-specific config (e.g., port for security group rule)
    public DateTime CreatedAt { get; set; }

    // Navigation
    public InfraDesign Design { get; set; } = null!;
    public DesignNode SourceNode { get; set; } = null!;
    public DesignNode TargetNode { get; set; } = null!;
}

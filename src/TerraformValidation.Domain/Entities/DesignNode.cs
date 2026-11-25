namespace TerraformValidation.Domain.Entities;

public class DesignNode
{
    public Guid Id { get; set; }
    public Guid DesignId { get; set; }
    public string ResourceType { get; set; } = null!; // e.g. aws_instance, aws_s3_bucket
    public string Label { get; set; } = null!;
    public string TerraformName { get; set; } = null!; // e.g. "web_server" (resource name in HCL)
    public double PositionX { get; set; }
    public double PositionY { get; set; }
    public double Width { get; set; } = 180;
    public double Height { get; set; } = 80;
    public string ConfigJson { get; set; } = "{}"; // Resource-specific configuration
    public string? ParentNodeId { get; set; } // For containment (e.g., subnet inside VPC)
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public InfraDesign Design { get; set; } = null!;
}

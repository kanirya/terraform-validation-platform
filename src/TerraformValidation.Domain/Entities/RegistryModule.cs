namespace TerraformValidation.Domain.Entities;

public class RegistryModule
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string Namespace { get; set; } = null!;
    public string Provider { get; set; } = null!;
    public string? Description { get; set; }
    public string? SourceUrl { get; set; }
    public int DownloadCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<RegistryModuleVersion> Versions { get; set; } = new();
}

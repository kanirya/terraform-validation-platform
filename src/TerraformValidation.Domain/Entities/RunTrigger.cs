namespace TerraformValidation.Domain.Entities;

public class RunTrigger
{
    public Guid Id { get; set; }
    public Guid SourceWorkspaceId { get; set; }
    public Guid DestinationWorkspaceId { get; set; }
    public Guid OrganizationId { get; set; }
    public string CreatedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}

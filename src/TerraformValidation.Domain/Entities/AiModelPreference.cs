namespace TerraformValidation.Domain.Entities;

public class AiModelPreference
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? WorkspaceId { get; set; } // null = user-level default
    public string ProviderId { get; set; } = null!;
}

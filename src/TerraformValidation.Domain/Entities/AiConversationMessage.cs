namespace TerraformValidation.Domain.Entities;

public class AiConversationMessage
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Role { get; set; } = null!; // user, assistant
    public string Content { get; set; } = null!;
    public string ProviderId { get; set; } = null!;
    public DateTime Timestamp { get; set; }
}

namespace TerraformValidation.Domain.Entities;

public class WebhookRegistration
{
    public Guid Id { get; set; }
    public string Url { get; set; } = null!;
    public string Secret { get; set; } = null!;
    public List<string> Events { get; set; } = new();
    public string? Environment { get; set; }
    public string? ProjectId { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string Scope { get; set; } = "workspace";
    public Guid? ScopeId { get; set; }
    public Guid? OrganizationId { get; set; }
}

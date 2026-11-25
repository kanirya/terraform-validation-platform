namespace TerraformValidation.Domain.Entities;

public class AuditEntry
{
    public Guid Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string UserId { get; set; } = null!;
    public string Operation { get; set; } = null!;
    public string? TargetEnvironment { get; set; }
    public Guid? TargetRunId { get; set; }
    public string Outcome { get; set; } = null!;
    public Dictionary<string, object>? Details { get; set; }
    public Guid? CorrelationId { get; set; }

    // Enterprise audit fields
    public Guid? OrganizationId { get; set; }
    public string? IpAddress { get; set; }
    public string? ResourceType { get; set; }
    public string? ResourceId { get; set; }
    public string? ActorEmail { get; set; }
}

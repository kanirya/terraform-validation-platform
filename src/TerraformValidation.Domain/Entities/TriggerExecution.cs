namespace TerraformValidation.Domain.Entities;

public class TriggerExecution
{
    public Guid Id { get; set; }
    public Guid TriggerId { get; set; }
    public Guid SourceRunId { get; set; }
    public Guid DestinationRunId { get; set; }
    public DateTime TriggeredAt { get; set; }
    public string Status { get; set; } = null!; // "triggered", "completed", "failed"
}

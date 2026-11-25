namespace TerraformValidation.Domain.Entities;

public class ExecutionQueueItem
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public string Environment { get; set; } = null!;
    public DateTime EnqueuedAt { get; set; }
    public string Status { get; set; } = null!;
}

namespace TerraformValidation.Domain.Entities;

public class DriftSchedule
{
    public Guid WorkspaceId { get; set; }
    public bool Enabled { get; set; }
    public int IntervalHours { get; set; } = 24; // 1, 6, 12, or 24
    public DateTime? LastRunAt { get; set; }
    public DateTime? NextRunAt { get; set; }
}

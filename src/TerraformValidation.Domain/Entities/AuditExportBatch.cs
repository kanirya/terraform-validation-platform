namespace TerraformValidation.Domain.Entities;

public class AuditExportBatch
{
    public Guid Id { get; set; }
    public Guid DestinationId { get; set; }
    public string Status { get; set; } = "pending"; // pending, delivered, failed
    public int EventCount { get; set; }
    public int RetryCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Earliest time the batch is eligible for its next delivery attempt. Set when a delivery
    /// fails and a retry is scheduled using exponential backoff; null when the batch has never
    /// failed, has been delivered, or has been moved to the dead-letter queue (Requirement 23.6).
    /// </summary>
    public DateTime? NextRetryAt { get; set; }

    // Navigation
    public ExportDestination Destination { get; set; } = null!;
}

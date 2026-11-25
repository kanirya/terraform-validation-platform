namespace TerraformValidation.Domain.Entities;

public class WebhookDelivery
{
    public Guid Id { get; set; }
    public Guid WebhookId { get; set; }
    public Guid EventId { get; set; }
    public string EventType { get; set; } = null!;
    public int Attempt { get; set; }
    public string Status { get; set; } = null!;
    public int? HttpStatus { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? RequestPayload { get; set; }
}

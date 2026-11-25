using System.Text.Json;

namespace TerraformValidation.Domain.Entities;

public class PlanArtifact
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public string StorageBackend { get; set; } = "postgres";
    public string? S3Key { get; set; }
    public string? S3Bucket { get; set; }
    public long SizeBytes { get; set; }
    public JsonDocument? PlanJson { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public Run Run { get; set; } = null!;
}

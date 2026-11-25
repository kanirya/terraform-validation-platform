namespace TerraformValidation.Domain.Entities;

public class CacheEntry
{
    public Guid Id { get; set; }
    public string CacheKey { get; set; } = null!;
    public Guid RunId { get; set; }
    public Guid? ReportId { get; set; }
    public string ArtifactRef { get; set; } = null!;
    public DateTime CachedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public int HitCount { get; set; }
}

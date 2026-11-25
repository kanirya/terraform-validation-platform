namespace TerraformValidation.Application.DTOs;

public record CachedPlanResult(
    Guid RunId,
    string CacheKey,
    ArtifactReference ArtifactRef,
    Guid ReportId,
    DateTime CachedAt,
    DateTime ExpiresAt);

public record ArtifactReference(
    Guid RunId,
    string Type,
    string StorageBackend,
    string? S3Key,
    string? S3Bucket,
    long SizeBytes);

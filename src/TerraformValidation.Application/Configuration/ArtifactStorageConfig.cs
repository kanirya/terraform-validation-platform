namespace TerraformValidation.Application.Configuration;

public class ArtifactStorageConfig
{
    public string S3Bucket { get; set; } = string.Empty;
    public long JsonSizeThresholdBytes { get; set; } = 1_048_576;
    public int SignedUrlTtlSeconds { get; set; } = 3600;
}

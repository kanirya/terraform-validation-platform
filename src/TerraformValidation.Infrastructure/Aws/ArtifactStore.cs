using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Aws;

public class ArtifactStore : IArtifactStore
{
    private readonly IAmazonS3 _s3Client;
    private readonly ArtifactStorageConfig _config;

    public ArtifactStore(IAmazonS3 s3Client, IOptions<ArtifactStorageConfig> config)
    {
        _s3Client = s3Client;
        _config = config.Value;
    }

    public async Task<ArtifactReference> StorePlanBinaryAsync(
        Guid runId, byte[] binary, CancellationToken ct = default)
    {
        var key = $"artifacts/{runId}/plan.bin";

        using var stream = new MemoryStream(binary);
        var request = new PutObjectRequest
        {
            BucketName = _config.S3Bucket,
            Key = key,
            InputStream = stream
        };

        await _s3Client.PutObjectAsync(request, ct);

        return new ArtifactReference(
            RunId: runId,
            Type: "plan-binary",
            StorageBackend: "s3",
            S3Key: key,
            S3Bucket: _config.S3Bucket,
            SizeBytes: binary.Length);
    }

    public async Task<ArtifactReference> StorePlanJsonAsync(
        Guid runId, JsonDocument planJson, CancellationToken ct = default)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(planJson);

        // If size exceeds threshold, store in S3; otherwise return reference for PostgreSQL storage
        if (jsonBytes.Length > _config.JsonSizeThresholdBytes)
        {
            var key = $"artifacts/{runId}/plan.json";

            using var stream = new MemoryStream(jsonBytes);
            var request = new PutObjectRequest
            {
                BucketName = _config.S3Bucket,
                Key = key,
                InputStream = stream,
                ContentType = "application/json"
            };

            await _s3Client.PutObjectAsync(request, ct);

            return new ArtifactReference(
                RunId: runId,
                Type: "plan-json",
                StorageBackend: "s3",
                S3Key: key,
                S3Bucket: _config.S3Bucket,
                SizeBytes: jsonBytes.Length);
        }

        // Small enough for PostgreSQL storage
        return new ArtifactReference(
            RunId: runId,
            Type: "plan-json",
            StorageBackend: "postgres",
            S3Key: null,
            S3Bucket: null,
            SizeBytes: jsonBytes.Length);
    }

    public Task<string> GenerateSignedUrlAsync(
        ArtifactReference reference, int expiresInSeconds, CancellationToken ct = default)
    {
        var ttl = expiresInSeconds > 0 ? expiresInSeconds : _config.SignedUrlTtlSeconds;

        var request = new GetPreSignedUrlRequest
        {
            BucketName = reference.S3Bucket ?? _config.S3Bucket,
            Key = reference.S3Key!,
            Expires = DateTime.UtcNow.AddSeconds(ttl)
        };

        var url = _s3Client.GetPreSignedURL(request);
        return Task.FromResult(url);
    }

    public async Task DeleteArtifactsAsync(Guid runId, CancellationToken ct = default)
    {
        var prefix = $"artifacts/{runId}/";

        var listRequest = new ListObjectsV2Request
        {
            BucketName = _config.S3Bucket,
            Prefix = prefix
        };

        var listResponse = await _s3Client.ListObjectsV2Async(listRequest, ct);

        if (listResponse.S3Objects.Count == 0)
            return;

        var deleteRequest = new DeleteObjectsRequest
        {
            BucketName = _config.S3Bucket,
            Objects = listResponse.S3Objects
                .Select(o => new KeyVersion { Key = o.Key })
                .ToList()
        };

        await _s3Client.DeleteObjectsAsync(deleteRequest, ct);
    }
}

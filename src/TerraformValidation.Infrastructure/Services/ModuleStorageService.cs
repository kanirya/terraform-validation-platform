using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class ModuleStorageService : IModuleStorageService
{
    private readonly IAmazonS3 _s3;
    private readonly string _bucket;

    public ModuleStorageService(IAmazonS3 s3, IOptions<ArtifactStorageConfig> config)
    {
        _s3 = s3;
        _bucket = config.Value.S3Bucket;
    }

    public async Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default)
    {
        var key = $"modules/{orgId}/{moduleId}/{version}/module.tar.gz";
        await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = archive,
            ContentType = "application/gzip"
        }, ct);
        return key;
    }

    public async Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default)
    {
        var resp = await _s3.GetObjectAsync(_bucket, archivePath, ct);
        return resp.ResponseStream;
    }
}

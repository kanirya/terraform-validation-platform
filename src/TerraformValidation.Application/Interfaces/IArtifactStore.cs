using System.Text.Json;
using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IArtifactStore
{
    Task<ArtifactReference> StorePlanBinaryAsync(Guid runId, byte[] binary, CancellationToken ct = default);
    Task<ArtifactReference> StorePlanJsonAsync(Guid runId, JsonDocument planJson, CancellationToken ct = default);
    Task<string> GenerateSignedUrlAsync(ArtifactReference reference, int expiresInSeconds, CancellationToken ct = default);
    Task DeleteArtifactsAsync(Guid runId, CancellationToken ct = default);
}

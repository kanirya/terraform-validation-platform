namespace TerraformValidation.Application.Interfaces;

public interface ITagService
{
    Task<List<string>> GetTagsAsync(Guid workspaceId, CancellationToken ct);
    Task SetTagsAsync(Guid workspaceId, List<string> tags, CancellationToken ct);
    Task<List<string>> GetOrgTagsAsync(Guid orgId, string? prefix, CancellationToken ct);
}

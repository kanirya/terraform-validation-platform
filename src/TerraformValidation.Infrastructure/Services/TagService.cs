using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class TagService : ITagService
{
    private readonly PlatformDbContext _db;
    private static readonly Regex TagPattern = new(@"^[a-z0-9_-]{1,50}$", RegexOptions.Compiled);
    private const int MaxTagsPerWorkspace = 20;

    public TagService(PlatformDbContext db)
    {
        _db = db;
    }

    public async Task<List<string>> GetTagsAsync(Guid workspaceId, CancellationToken ct)
    {
        var ws = await _db.Workspaces.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        return ws?.Tags ?? new List<string>();
    }

    public async Task SetTagsAsync(Guid workspaceId, List<string> tags, CancellationToken ct)
    {
        ValidateTags(tags);

        var ws = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct)
            ?? throw new InvalidOperationException($"Workspace '{workspaceId}' not found");

        ws.Tags = tags;
        ws.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<string>> GetOrgTagsAsync(Guid orgId, string? prefix, CancellationToken ct)
    {
        var workspaces = await _db.Workspaces.AsNoTracking()
            .Where(w => w.OrganizationId == orgId)
            .Select(w => w.Tags)
            .ToListAsync(ct);

        var allTags = workspaces
            .SelectMany(t => t)
            .Distinct()
            .Where(t => string.IsNullOrEmpty(prefix) ||
                        t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t)
            .ToList();

        return allTags;
    }

    public static void ValidateTags(List<string> tags)
    {
        if (tags.Count > MaxTagsPerWorkspace)
            throw new ArgumentException($"Maximum {MaxTagsPerWorkspace} tags per workspace allowed.");

        foreach (var tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag))
                throw new ArgumentException("Tags must not be empty.");
            if (!TagPattern.IsMatch(tag))
                throw new ArgumentException(
                    $"Tag '{tag}' is invalid. Tags must be lowercase alphanumeric with hyphens and underscores, max 50 characters.");
        }
    }
}

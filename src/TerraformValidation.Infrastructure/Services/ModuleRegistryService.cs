using System.Text.RegularExpressions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class ModuleRegistryService : IModuleRegistryService
{
    private readonly IModuleRegistryRepository _modules;
    private readonly IModuleVersionRepository _versions;
    private readonly IModuleStorageService _storage;
    private readonly IModuleMetadataExtractor _extractor;
    private static readonly Regex SemverRegex = new(@"^\d+\.\d+\.\d+$", RegexOptions.Compiled);
    private const long MaxArchiveSize = 50 * 1024 * 1024; // 50 MB

    /// <summary>Registry host used when rendering Terraform source reference snippets.</summary>
    public const string RegistryHost = "app.example.com";

    public ModuleRegistryService(IModuleRegistryRepository modules, IModuleVersionRepository versions, IModuleStorageService storage, IModuleMetadataExtractor extractor)
    {
        _modules = modules; _versions = versions; _storage = storage; _extractor = extractor;
    }

    public async Task<RegistryModule> CreateModuleAsync(Guid orgId, string name, string @namespace, string provider, string? description, CancellationToken ct = default)
    {
        var existing = await _modules.GetByNameAsync(orgId, @namespace, name, provider, ct);
        if (existing is not null) throw new InvalidOperationException("Module already exists with this name/namespace/provider combination");

        var module = new RegistryModule
        {
            Id = Guid.NewGuid(), OrganizationId = orgId, Name = name,
            Namespace = @namespace, Provider = provider, Description = description,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        return await _modules.AddAsync(module, ct);
    }

    public async Task<RegistryModuleVersion> PublishVersionAsync(Guid moduleId, string version, Stream archive, CancellationToken ct = default)
    {
        if (!SemverRegex.IsMatch(version))
            throw new ArgumentException("Version must be semantic (MAJOR.MINOR.PATCH)");

        var existing = await _versions.GetAsync(moduleId, version, ct);
        if (existing is not null) throw new InvalidOperationException($"Version {version} already exists");

        if (archive.Length > MaxArchiveSize)
            throw new InvalidOperationException($"Archive exceeds maximum size of 50 MB");

        var module = await _modules.GetByIdAsync(moduleId, ct) ?? throw new InvalidOperationException("Module not found");

        // Extract metadata
        var metadata = await _extractor.ExtractAsync(archive, ct);
        archive.Position = 0;

        // Upload to S3
        var archivePath = await _storage.UploadArchiveAsync(module.OrganizationId, moduleId, version, archive, ct);

        var ver = new RegistryModuleVersion
        {
            Id = Guid.NewGuid(), ModuleId = moduleId, Version = version,
            ArchivePath = archivePath, ArchiveSize = archive.Length,
            Readme = metadata.Readme,
            InputVariablesJson = System.Text.Json.JsonSerializer.Serialize(metadata.InputVariables),
            OutputsJson = System.Text.Json.JsonSerializer.Serialize(metadata.Outputs),
            RequiredProvidersJson = System.Text.Json.JsonSerializer.Serialize(metadata.RequiredProviders),
            ResourceTypesJson = System.Text.Json.JsonSerializer.Serialize(metadata.ResourceTypes),
            PublishedAt = DateTime.UtcNow
        };
        return await _versions.AddAsync(ver, ct);
    }

    public async Task<Stream> DownloadVersionAsync(Guid moduleId, string version, CancellationToken ct = default)
    {
        var ver = await _versions.GetAsync(moduleId, version, ct) ?? throw new InvalidOperationException("Version not found");
        await _versions.IncrementDownloadCountAsync(ver.Id, ct);
        return await _storage.DownloadArchiveAsync(ver.ArchivePath, ct);
    }

    public async Task<ModuleSearchResult> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
    {
        // Normalize paging inputs to safe bounds.
        if (offset < 0) offset = 0;
        if (limit <= 0) limit = 20;

        var (items, total) = await _modules.SearchAsync(orgId, query, offset, limit, ct);

        var summaries = new List<ModuleSummary>(items.Count);
        foreach (var module in items)
        {
            var latest = await ResolveLatestVersionAsync(module.Id, ct);
            summaries.Add(new ModuleSummary(
                module.Id,
                module.Name,
                module.Namespace,
                module.Provider,
                module.Description,
                latest,
                module.DownloadCount,
                GenerateSourceReference(module)));
        }

        var page = (offset / limit) + 1;
        return new ModuleSearchResult(summaries, total, page, limit);
    }

    public string GenerateSourceReference(RegistryModule module)
    {
        // Format required by spec: source = "app.example.com/{org}/{module}/{provider}"
        // where org = namespace, module = name, provider = provider.
        return $"source = \"{RegistryHost}/{module.Namespace}/{module.Name}/{module.Provider}\"";
    }

    /// <summary>
    /// Returns the highest semantic version string published for a module, or null when none exist.
    /// </summary>
    private async Task<string?> ResolveLatestVersionAsync(Guid moduleId, CancellationToken ct)
    {
        var versions = await _versions.GetAllForModuleAsync(moduleId, ct);
        if (versions.Count == 0) return null;

        return versions
            .OrderByDescending(v => ParseVersion(v.Version))
            .ThenByDescending(v => v.PublishedAt)
            .First()
            .Version;
    }

    /// <summary>
    /// Parses a MAJOR.MINOR.PATCH version into a comparable tuple; unparseable parts sort lowest.
    /// </summary>
    private static (int Major, int Minor, int Patch) ParseVersion(string version)
    {
        var parts = version.Split('.');
        int Get(int i) => parts.Length > i && int.TryParse(parts[i], out var n) ? n : 0;
        return (Get(0), Get(1), Get(2));
    }

    public async Task<RegistryModule> GetDetailAsync(Guid moduleId, CancellationToken ct = default)
        => await _modules.GetByIdAsync(moduleId, ct) ?? throw new InvalidOperationException("Module not found");

    public async Task DeleteVersionAsync(Guid moduleId, string version, CancellationToken ct = default)
    {
        var ver = await _versions.GetAsync(moduleId, version, ct) ?? throw new InvalidOperationException("Version not found");
        await _versions.DeleteAsync(ver.Id, ct);
    }
}

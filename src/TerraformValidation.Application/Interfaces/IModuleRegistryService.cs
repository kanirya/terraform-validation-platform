using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IModuleRegistryService
{
    Task<RegistryModule> CreateModuleAsync(Guid orgId, string name, string @namespace, string provider, string? description, CancellationToken ct = default);
    Task<RegistryModuleVersion> PublishVersionAsync(Guid moduleId, string version, Stream archive, CancellationToken ct = default);
    Task<Stream> DownloadVersionAsync(Guid moduleId, string version, CancellationToken ct = default);
    Task<ModuleSearchResult> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default);
    Task<RegistryModule> GetDetailAsync(Guid moduleId, CancellationToken ct = default);
    Task DeleteVersionAsync(Guid moduleId, string version, CancellationToken ct = default);

    /// <summary>
    /// Builds the copy-to-clipboard Terraform source reference snippet for a module,
    /// e.g. <c>source = "app.example.com/{org}/{module}/{provider}"</c>.
    /// </summary>
    string GenerateSourceReference(RegistryModule module);
}

public interface IModuleStorageService
{
    Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default);
    Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default);
}

public interface IModuleMetadataExtractor
{
    Task<ModuleMetadataResult> ExtractAsync(Stream archive, CancellationToken ct = default);
}

public record ModuleSearchResult(List<ModuleSummary> Items, int TotalCount, int Page, int PageSize);

/// <summary>
/// Lightweight catalog projection used for module discovery/search results.
/// Includes the latest published version, download count, and a ready-to-use
/// Terraform source reference snippet.
/// </summary>
public record ModuleSummary(
    Guid Id,
    string Name,
    string Namespace,
    string Provider,
    string? Description,
    string? LatestVersion,
    int DownloadCount,
    string SourceReference);
public record ModuleMetadataResult(
    List<ModuleVariableInfo> InputVariables,
    List<ModuleOutputInfo> Outputs,
    List<string> RequiredProviders,
    List<string> ResourceTypes,
    string? Readme);
public record ModuleVariableInfo(string Name, string Type, string? Description, string? Default);
public record ModuleOutputInfo(string Name, string? Description);

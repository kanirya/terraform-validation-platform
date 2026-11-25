namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Resolves private Module_Registry source references inside a workspace's Terraform
/// configuration during plan execution (Requirement 14.5). Registry references use the
/// form <c>source = "app.example.com/{org}/{module}/{provider}"</c> where org, module and
/// provider map to a module's namespace, name and provider. For each reference the specified
/// version is downloaded from the registry, extracted into a local directory, and the source
/// is rewritten to that local path so Terraform can consume it without a live registry protocol.
/// </summary>
public interface IModuleResolutionService
{
    /// <summary>
    /// Scans the root <c>.tf</c> files in <paramref name="sourceDirectory"/> for private registry
    /// module references, downloads the referenced versions (incrementing each version's download
    /// count), extracts them locally, and rewrites the source references to local paths.
    /// </summary>
    /// <param name="organizationId">The organization the workspace belongs to; module lookups are org-scoped. When null, resolution is skipped.</param>
    /// <param name="sourceDirectory">The Terraform configuration directory being planned.</param>
    Task<ModuleResolutionResult> ResolveModulesAsync(Guid? organizationId, string sourceDirectory, CancellationToken ct = default);
}

/// <summary>Outcome of a module resolution pass over a configuration directory.</summary>
public record ModuleResolutionResult(IReadOnlyList<ResolvedModuleReference> Modules)
{
    public int ResolvedCount => Modules.Count;

    public static ModuleResolutionResult Empty { get; } = new(Array.Empty<ResolvedModuleReference>());
}

/// <summary>A single private-registry module reference that was resolved and downloaded.</summary>
public record ResolvedModuleReference(
    string Namespace,
    string Name,
    string Provider,
    string Version,
    string LocalPath);

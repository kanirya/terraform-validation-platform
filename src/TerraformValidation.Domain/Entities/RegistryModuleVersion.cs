namespace TerraformValidation.Domain.Entities;

public class RegistryModuleVersion
{
    public Guid Id { get; set; }
    public Guid ModuleId { get; set; }
    public string Version { get; set; } = null!;
    public string ArchivePath { get; set; } = null!; // S3 key
    public long ArchiveSize { get; set; }
    public string? Changelog { get; set; }
    public string? Readme { get; set; }
    public int DownloadCount { get; set; }
    public string? InputVariablesJson { get; set; }
    public string? OutputsJson { get; set; }
    public string? RequiredProvidersJson { get; set; }
    public string? ResourceTypesJson { get; set; }
    public DateTime PublishedAt { get; set; }

    // Navigation
    public RegistryModule Module { get; set; } = null!;
}

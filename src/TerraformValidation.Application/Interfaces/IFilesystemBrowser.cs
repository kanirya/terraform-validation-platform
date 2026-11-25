using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IFilesystemBrowser
{
    Task<List<FilesystemEntryDto>> BrowseAsync(string? path = null, string? extensionFilter = null, CancellationToken ct = default);
}

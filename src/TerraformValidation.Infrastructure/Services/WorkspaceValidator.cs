using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class WorkspaceValidator : IWorkspaceValidator
{
    private readonly IWorkspaceRepository _repository;
    private readonly WorkspaceConfig _config;
    private static readonly Regex NamePattern = new(@"^[a-zA-Z0-9_-]{1,128}$", RegexOptions.Compiled);

    public WorkspaceValidator(IWorkspaceRepository repository, IOptions<WorkspaceConfig> config)
    {
        _repository = repository;
        _config = config.Value;
    }

    public async Task<List<ValidationErrorDto>> ValidateAsync(CreateWorkspaceRequest request, CancellationToken ct = default)
    {
        var errors = new List<ValidationErrorDto>();

        // Validate workspace name format
        if (string.IsNullOrWhiteSpace(request.Name) || !NamePattern.IsMatch(request.Name))
        {
            errors.Add(new ValidationErrorDto("Name",
                "Workspace name must be 1-128 characters and contain only alphanumeric characters, hyphens, and underscores."));
        }

        // Validate workspace name uniqueness
        if (!string.IsNullOrWhiteSpace(request.Name) && await _repository.ExistsByNameAsync(request.Name, ct))
        {
            errors.Add(new ValidationErrorDto("Name", $"A workspace with the name '{request.Name}' already exists."));
        }

        // Validate Terraform directory exists and is a directory (skip for VCS URLs)
        var isVcsUrl = request.TerraformDirectoryPath.StartsWith("http://") || request.TerraformDirectoryPath.StartsWith("https://");
        if (!isVcsUrl)
        {
            var resolvedDir = ResolvePath(request.TerraformDirectoryPath);
            if (resolvedDir is null || !Directory.Exists(resolvedDir))
            {
                errors.Add(new ValidationErrorDto("TerraformDirectoryPath",
                    $"Terraform directory does not exist: {request.TerraformDirectoryPath}"));
            }
            else
            {
                // Update the request path to the resolved full path
                request = request with { TerraformDirectoryPath = resolvedDir };

                // Validate directory contains at least one .tf file
                var tfFiles = Directory.GetFiles(resolvedDir, "*.tf");
                if (tfFiles.Length == 0)
                {
                    errors.Add(new ValidationErrorDto("TerraformDirectoryPath",
                        "Terraform directory must contain at least one .tf file."));
                }
            }
        }

        // Validate tfvars file (skip for VCS workspaces)
        if (!isVcsUrl)
        {
            var validExtensions = new[] { ".tfvars.json", ".tfvars", ".auto.tfvars", ".auto.tfvars.json" };
            var hasValidExt = validExtensions.Any(ext => request.TfvarsFilePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
            if (!hasValidExt && !string.IsNullOrWhiteSpace(request.TfvarsFilePath))
            {
                errors.Add(new ValidationErrorDto("TfvarsFilePath",
                    "Tfvars file must have a .tfvars or .tfvars.json extension."));
            }

            var resolvedTfvars = ResolveTfvarsPath(request.TfvarsFilePath, request.TerraformDirectoryPath);
            if (resolvedTfvars is null || !File.Exists(resolvedTfvars))
            {
                errors.Add(new ValidationErrorDto("TfvarsFilePath",
                    $"Tfvars file does not exist: {request.TfvarsFilePath}"));
            }
            else
            {
                request = request with { TfvarsFilePath = resolvedTfvars };

                // Validate tfvars.json files contain valid JSON
                if (resolvedTfvars.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var content = await File.ReadAllTextAsync(resolvedTfvars, ct);
                        JsonDocument.Parse(content);
                    }
                    catch (JsonException ex)
                    {
                        errors.Add(new ValidationErrorDto("TfvarsFilePath",
                            $"Tfvars file contains invalid JSON: {ex.Message}"));
                    }
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// Resolves a path that could be: absolute, relative name, or subdirectory name.
    /// Searches AllowedRoots for the directory.
    /// </summary>
    private string? ResolvePath(string path)
    {
        // Already absolute and exists
        if (Path.IsPathRooted(path) && Directory.Exists(path))
            return Path.GetFullPath(path);

        // Try resolving against each allowed root
        var roots = _config.AllowedRoots ?? [];
        foreach (var root in roots)
        {
            var candidate = Path.Combine(root, path);
            if (Directory.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        // Try current directory as fallback
        if (Directory.Exists(path))
            return Path.GetFullPath(path);

        return null;
    }

    /// <summary>
    /// Resolves tfvars file path. Tries: absolute, relative to tf dir, in allowed roots.
    /// </summary>
    private string? ResolveTfvarsPath(string tfvarsPath, string terraformDir)
    {
        // Already absolute
        if (Path.IsPathRooted(tfvarsPath) && File.Exists(tfvarsPath))
            return Path.GetFullPath(tfvarsPath);

        // Relative to the terraform directory (most common case)
        var resolvedDir = ResolvePath(terraformDir) ?? terraformDir;
        if (Directory.Exists(resolvedDir))
        {
            var inDir = Path.Combine(resolvedDir, tfvarsPath);
            if (File.Exists(inDir))
                return Path.GetFullPath(inDir);
        }

        // Try in each allowed root
        var roots = _config.AllowedRoots ?? [];
        foreach (var root in roots)
        {
            var candidate = Path.Combine(root, tfvarsPath);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        // Try as-is
        if (File.Exists(tfvarsPath))
            return Path.GetFullPath(tfvarsPath);

        return null;
    }
}

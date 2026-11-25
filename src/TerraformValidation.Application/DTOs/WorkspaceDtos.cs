using System.ComponentModel.DataAnnotations;

namespace TerraformValidation.Application.DTOs;

public record CreateWorkspaceRequest(
    [Required, StringLength(128, MinimumLength = 1), RegularExpression(@"^[\w\-]+$", ErrorMessage = "Name must be alphanumeric, hyphens, or underscores")]
    string Name,
    [Required, StringLength(500)]
    string TerraformDirectoryPath,
    [Required, StringLength(500)]
    string TfvarsFilePath,
    [Required, StringLength(50)]
    string EnvironmentName,
    // Environment tier selector (Requirement 6.2). Optional — defaults to "development" (Requirement 6.4).
    [StringLength(50)] string? EnvironmentTier = null);

public record UpdateWorkspaceRequest(
    [StringLength(500)] string? TerraformDirectoryPath,
    [StringLength(500)] string? TfvarsFilePath,
    [StringLength(50)] string? EnvironmentName,
    // Environment tier selector (Requirement 6.2). When omitted the existing tier is preserved.
    [StringLength(50)] string? EnvironmentTier = null);

public record WorkspaceResponse(
    Guid Id,
    string Name,
    string TerraformDirectoryPath,
    string TfvarsFilePath,
    string EnvironmentName,
    string EnvironmentTier,
    string SourceType,
    Guid? OrganizationId,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record FilesystemEntryDto(
    string Name,
    string FullPath,
    EntryType Type,
    long? SizeBytes);

public enum EntryType { Directory, File }

public record ValidationErrorDto(string Field, string Message);

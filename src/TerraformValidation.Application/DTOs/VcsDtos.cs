using System.ComponentModel.DataAnnotations;

namespace TerraformValidation.Application.DTOs;

public record ConnectVcsRequest(
    [Required, StringLength(20)] string Provider,
    [Required, StringLength(500), Url] string RepositoryUrl,
    [Required, StringLength(100)] string Branch,
    [StringLength(300)] string? TerraformDirectory,
    [StringLength(300)] string? TfvarsPath,
    [Required, StringLength(500)] string PersonalAccessToken,
    [StringLength(200)] string? OrganizationName,
    [StringLength(200)] string? ProjectName);

public record UpdateVcsRequest(
    string? Branch,
    string? TerraformDirectory,
    string? TfvarsPath,
    string? PersonalAccessToken,
    string? OrganizationName,
    string? ProjectName);

public record VcsConnectionResponse(
    Guid Id,
    Guid WorkspaceId,
    string Provider,
    string RepositoryUrl,
    string Branch,
    string? TerraformDirectory,
    string? TfvarsPath,
    string? OrganizationName,
    string? ProjectName,
    string? LastCommitSha,
    string? LastSyncError,
    DateTime? LastSyncedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record TestVcsRequest(
    string Provider,
    string RepositoryUrl,
    string PersonalAccessToken,
    string? OrganizationName,
    string? ProjectName);

public record TestVcsResponse(bool Success, string? Error);

public record ListVcsReposRequest(
    string Provider,
    string PersonalAccessToken,
    string? OrganizationName);

public record VcsRepoDto(
    string Name,
    string FullName,
    string CloneUrl,
    string? DefaultBranch,
    string? Description);

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Exceptions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;
// EnvironmentTiers lives in TerraformValidation.Domain.ValueObjects (imported above).

namespace TerraformValidation.Infrastructure.Services;

public class WorkspaceService : IWorkspaceService
{
    private readonly IWorkspaceRepository _repository;
    private readonly IWorkspaceValidator _validator;
    private readonly IPipelineOrchestrator _orchestrator;
    private readonly WorkspaceConfig _workspaceConfig;
    private readonly GitCloneService _git;
    private readonly PlatformDbContext _db;

    public WorkspaceService(
        IWorkspaceRepository repository,
        IWorkspaceValidator validator,
        IPipelineOrchestrator orchestrator,
        IOptions<WorkspaceConfig> workspaceConfig,
        GitCloneService git,
        PlatformDbContext db)
    {
        _repository = repository;
        _validator = validator;
        _orchestrator = orchestrator;
        _workspaceConfig = workspaceConfig.Value;
        _git = git;
        _db = db;
    }

    public async Task<WorkspaceResponse> CreateAsync(CreateWorkspaceRequest request, CancellationToken ct = default, Guid? organizationId = null)
    {
        // Resolve partial paths: if the path isn't absolute, search AllowedRoots for it
        var resolvedTfDir = ResolvePath(request.TerraformDirectoryPath, isDirectory: true);
        var resolvedTfvars = ResolveTfvarsFile(request.TfvarsFilePath, resolvedTfDir);
        var resolvedRequest = request with
        {
            TerraformDirectoryPath = resolvedTfDir,
            TfvarsFilePath = resolvedTfvars
        };

        var errors = await _validator.ValidateAsync(resolvedRequest, ct);
        if (errors.Count > 0)
            throw new WorkspaceValidationException(errors);

        var tier = NormalizeTier(resolvedRequest.EnvironmentTier);

        var entity = new WorkspaceEntity
        {
            Id = Guid.NewGuid(),
            Name = resolvedRequest.Name,
            TerraformDirectoryPath = resolvedRequest.TerraformDirectoryPath,
            TfvarsFilePath = resolvedRequest.TfvarsFilePath,
            EnvironmentName = resolvedRequest.EnvironmentName,
            EnvironmentTier = tier,
            OrganizationId = organizationId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        await _repository.AddAsync(entity, ct);
        return ToResponse(entity);
    }

    public async Task<WorkspaceResponse?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _repository.GetByIdAsync(id, ct);
        return entity is null ? null : ToResponse(entity);
    }

    public async Task<List<WorkspaceResponse>> ListAsync(string? environmentFilter = null, CancellationToken ct = default)
    {
        var entities = await _repository.GetAllAsync(environmentFilter, ct);
        return entities.Select(ToResponse).ToList();
    }

    public async Task<WorkspaceResponse> UpdateAsync(Guid id, UpdateWorkspaceRequest request, CancellationToken ct = default)
    {
        var entity = await _repository.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Workspace", id);

        if (request.TerraformDirectoryPath is not null)
            entity.TerraformDirectoryPath = request.TerraformDirectoryPath;
        if (request.TfvarsFilePath is not null)
            entity.TfvarsFilePath = request.TfvarsFilePath;
        if (request.EnvironmentName is not null)
            entity.EnvironmentName = request.EnvironmentName;
        if (request.EnvironmentTier is not null)
            entity.EnvironmentTier = NormalizeTier(request.EnvironmentTier);

        entity.UpdatedAt = DateTime.UtcNow;
        await _repository.UpdateAsync(entity, ct);
        return ToResponse(entity);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _repository.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Workspace", id);

        await _repository.DeleteAsync(id, ct);
    }

    public async Task<Guid> TriggerRunAsync(Guid workspaceId, CancellationToken ct = default, bool refreshFirst = false, string? initiatedBy = null)
    {
        var entity = await _repository.GetByIdAsync(workspaceId, ct)
            ?? throw new NotFoundException("Workspace", workspaceId);

        var tfDir = entity.TerraformDirectoryPath;
        var tfvarsPath = entity.TfvarsFilePath;

        // If VCS workspace, clone/pull the repo first
        if (entity.SourceType != "local")
        {
            var vcs = await _db.VcsConnections.FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId, ct);
            if (vcs is not null)
            {
                var localPath = await _git.CloneOrPullAsync(vcs, ct);
                tfDir = localPath;

                // Update workspace paths to the cloned local directory
                entity.TerraformDirectoryPath = localPath;
                if (!string.IsNullOrWhiteSpace(vcs.TfvarsPath))
                    entity.TfvarsFilePath = Path.Combine(localPath, vcs.TfvarsPath.TrimStart('/').TrimStart('\\'));
                tfvarsPath = entity.TfvarsFilePath;

                entity.UpdatedAt = DateTime.UtcNow;
                await _repository.UpdateAsync(entity, ct);
                await _db.SaveChangesAsync(ct);
            }
        }

        var runRequest = new RunRequest(
            Environment: EnvironmentName.Parse(entity.EnvironmentName),
            Mode: ExecutionMode.PlanOnly,
            TerraformVersion: null,
            SourceRef: new SourceReference(tfDir, tfvarsPath),
            InitiatedBy: initiatedBy ?? "workspace-trigger",
            WorkspaceId: workspaceId,
            RefreshFirst: refreshFirst);

        return await _orchestrator.StartRunAsync(runRequest, ct);
    }

    public async Task<List<Run>> ListRunsForWorkspaceAsync(Guid workspaceId, string terraformDirectoryPath, CancellationToken ct = default)
    {
        // Runs linked to the workspace, plus older unlinked runs that used its directory.
        // (Previously every run of every workspace was loaded into memory and matched by path.)
        var candidates = await _db.Runs
            .Where(r => r.WorkspaceId == workspaceId || r.WorkspaceId == null)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);

        return candidates
            .Where(r => r.WorkspaceId == workspaceId ||
                (r.SourceRef?.Repository != null &&
                 string.Equals(r.SourceRef.Repository, terraformDirectoryPath, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private static WorkspaceResponse ToResponse(WorkspaceEntity entity) => new(
        Id: entity.Id,
        Name: entity.Name,
        TerraformDirectoryPath: entity.TerraformDirectoryPath,
        TfvarsFilePath: entity.TfvarsFilePath,
        EnvironmentName: entity.EnvironmentName,
        EnvironmentTier: EnvironmentTiers.Normalize(entity.EnvironmentTier),
        SourceType: entity.SourceType,
        OrganizationId: entity.OrganizationId,
        CreatedAt: entity.CreatedAt,
        UpdatedAt: entity.UpdatedAt);

    /// <summary>
    /// Validates and normalizes an environment tier. Throws <see cref="WorkspaceValidationException"/>
    /// when the tier is not one of the three supported values (Requirement 6.1). Null/blank defaults
    /// to "development" (Requirement 6.4).
    /// </summary>
    private static string NormalizeTier(string? tier)
    {
        if (!EnvironmentTiers.IsValid(tier))
        {
            throw new WorkspaceValidationException(new List<ValidationErrorDto>
            {
                new("EnvironmentTier", $"Environment tier must be one of: {string.Join(", ", EnvironmentTiers.All)}")
            });
        }

        return EnvironmentTiers.Normalize(tier);
    }

    /// <summary>
    /// If the path is not absolute, search recursively within AllowedRoots for a matching
    /// directory or file name. Returns the full resolved path, or the original if not found.
    /// </summary>
    private string ResolvePath(string path, bool isDirectory)
    {
        // If it's already an absolute path, return as-is
        if (Path.IsPathRooted(path))
            return path;

        // Search each AllowedRoot for a matching name
        foreach (var root in _workspaceConfig.AllowedRoots)
        {
            if (!Directory.Exists(root)) continue;

            try
            {
                if (isDirectory)
                {
                    // Search for directory by name (up to 3 levels deep)
                    var found = SearchDirectory(root, path, maxDepth: 4, currentDepth: 0);
                    if (found != null) return found;
                }
                else
                {
                    // Search for file by name (up to 4 levels deep)
                    var found = SearchFile(root, path, maxDepth: 5, currentDepth: 0);
                    if (found != null) return found;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Skip directories we can't access
            }
        }

        // Not found — return original, validator will catch it
        return path;
    }

    /// <summary>
    /// Resolves a tfvars file path by searching: 1) inside terraform dir, 2) AllowedRoots
    /// </summary>
    private string ResolveTfvarsFile(string tfvarsPath, string resolvedTfDir)
    {
        if (Path.IsPathRooted(tfvarsPath) && File.Exists(tfvarsPath))
            return tfvarsPath;

        // Search inside the resolved terraform directory first (most common case)
        if (Directory.Exists(resolvedTfDir))
        {
            var found = SearchFile(resolvedTfDir, tfvarsPath, maxDepth: 3, currentDepth: 0);
            if (found != null) return found;
        }

        // Fall back to general resolution
        return ResolvePath(tfvarsPath, isDirectory: false);
    }

    private static string? SearchDirectory(string root, string targetName, int maxDepth, int currentDepth)
    {
        if (currentDepth >= maxDepth) return null;

        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                var dirName = Path.GetFileName(dir);
                if (string.Equals(dirName, targetName, StringComparison.OrdinalIgnoreCase))
                    return dir;

                var found = SearchDirectory(dir, targetName, maxDepth, currentDepth + 1);
                if (found != null) return found;
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        return null;
    }

    private static string? SearchFile(string root, string targetName, int maxDepth, int currentDepth)
    {
        if (currentDepth >= maxDepth) return null;

        try
        {
            foreach (var file in Directory.GetFiles(root))
            {
                if (string.Equals(Path.GetFileName(file), targetName, StringComparison.OrdinalIgnoreCase))
                    return file;
            }

            foreach (var dir in Directory.GetDirectories(root))
            {
                var found = SearchFile(dir, targetName, maxDepth, currentDepth + 1);
                if (found != null) return found;
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        return null;
    }
}

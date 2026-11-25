using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class EnvironmentService : IEnvironmentService
{
    private const string DevelopmentTier = "development";
    private static readonly TimeSpan DevelopmentLockTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromMinutes(60);

    private readonly IEnvironmentConfigRepository _configRepo;
    private readonly IWorkspaceRepository _workspaceRepo;

    public EnvironmentService(IEnvironmentConfigRepository configRepo, IWorkspaceRepository workspaceRepo)
    {
        _configRepo = configRepo;
        _workspaceRepo = workspaceRepo;
    }

    public Task<TimeSpan> GetLockTimeoutAsync(string environmentTier, CancellationToken ct = default)
    {
        var timeout = IsDevelopment(environmentTier)
            ? DevelopmentLockTimeout
            : DefaultLockTimeout;

        return Task.FromResult(timeout);
    }

    public async Task<int> GetRequiredApproversAsync(Guid orgId, string environmentTier, CancellationToken ct = default)
    {
        var config = await _configRepo.GetByOrgAsync(orgId, ct);

        return Normalize(environmentTier) switch
        {
            "production" => config?.ProductionRequiredApprovers ?? 2,
            "staging" => config?.StagingRequiredApprovers ?? 1,
            _ => 0
        };
    }

    public Task<bool> RequiresApprovalAsync(string environmentTier, CancellationToken ct = default)
    {
        // Development workspaces auto-approve plan-to-apply transitions (Requirement 7.6).
        var requires = !IsDevelopment(environmentTier);
        return Task.FromResult(requires);
    }

    public async Task<int> ReleaseExpiredDevelopmentLocksAsync(CancellationToken ct = default)
    {
        var workspaces = await _workspaceRepo.GetAllAsync(ct: ct);
        var now = DateTime.UtcNow;
        var released = 0;

        foreach (var workspace in workspaces)
        {
            if (!workspace.IsLocked || !IsDevelopment(workspace.EnvironmentTier))
            {
                continue;
            }

            // Without a recorded lock time we cannot determine expiry; leave the lock intact.
            if (workspace.LockedAt is not { } lockedAt)
            {
                continue;
            }

            if (now - lockedAt.ToUniversalTime() < DevelopmentLockTimeout)
            {
                continue;
            }

            workspace.IsLocked = false;
            workspace.LockedBy = null;
            workspace.LockedAt = null;
            await _workspaceRepo.UpdateAsync(workspace, ct);
            released++;
        }

        return released;
    }

    // Requirement 6.4: a workspace with no environment assigned is treated as "development".
    private static bool IsDevelopment(string? environmentTier) =>
        Normalize(environmentTier) == DevelopmentTier;

    private static string Normalize(string? environmentTier) =>
        string.IsNullOrWhiteSpace(environmentTier)
            ? DevelopmentTier
            : environmentTier.Trim().ToLowerInvariant();
}

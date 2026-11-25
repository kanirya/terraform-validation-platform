using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// A single environment variable override projected for API responses. Sensitive values are masked
/// via <see cref="EnvironmentVariableOverrideService.MaskedValue"/>.
/// </summary>
public record EnvironmentOverrideView(
    Guid Id,
    Guid WorkspaceVariableId,
    string EnvironmentTier,
    string Value,
    bool Sensitive);

public class EnvironmentVariableOverrideService
{
    /// <summary>Placeholder returned in API responses in place of a sensitive value.</summary>
    public const string MaskedValue = "***SENSITIVE***";

    private readonly PlatformDbContext _db;

    public EnvironmentVariableOverrideService(PlatformDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Merges base workspace variables with the overrides for the given <paramref name="environmentTier"/>.
    /// A base variable's value is replaced only when an override exists for the tier; otherwise the base
    /// value is retained (fallback).
    /// </summary>
    public async Task<List<WorkspaceVariable>> MergeVariablesAsync(Guid workspaceId, string environmentTier, CancellationToken ct = default)
    {
        var baseVariables = await _db.WorkspaceVariables
            .Where(v => v.WorkspaceId == workspaceId)
            .ToListAsync(ct);

        var variableIds = baseVariables.Select(v => v.Id).ToList();

        var overrides = await _db.Set<EnvironmentVariableOverride>()
            .Where(o => variableIds.Contains(o.WorkspaceVariableId)
                && o.EnvironmentTier == environmentTier)
            .ToListAsync(ct);

        ApplyTierOverrides(baseVariables, overrides);

        return baseVariables;
    }

    /// <summary>
    /// Pure merge logic (no I/O): applies the supplied tier-specific overrides onto the base
    /// variables in place. A base variable's value is replaced only when an override exists for it;
    /// otherwise the base value is retained (fallback). A merged variable is sensitive when either
    /// the base variable or the applied override is flagged sensitive.
    /// </summary>
    public static void ApplyTierOverrides(
        List<WorkspaceVariable> baseVariables,
        IReadOnlyCollection<EnvironmentVariableOverride> tierOverrides)
    {
        var overridesByVarId = tierOverrides.ToDictionary(o => o.WorkspaceVariableId);

        foreach (var variable in baseVariables)
        {
            if (overridesByVarId.TryGetValue(variable.Id, out var ov))
            {
                variable.Value = ov.Value;
                // Preserve sensitivity: sensitive if either the base variable or the override is flagged.
                variable.Sensitive = variable.Sensitive || ov.IsSensitive;
            }
        }
    }

    /// <summary>
    /// Returns all environment variable overrides for a workspace, projected for API responses with
    /// sensitive values masked. An override is masked when either the override itself or its base
    /// workspace variable is flagged sensitive (Requirement 9.6).
    /// </summary>
    public async Task<List<EnvironmentOverrideView>> GetOverridesForDisplayAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var baseVariables = await _db.WorkspaceVariables
            .Where(v => v.WorkspaceId == workspaceId)
            .ToListAsync(ct);

        var sensitiveByVarId = baseVariables.ToDictionary(v => v.Id, v => v.Sensitive);
        var variableIds = baseVariables.Select(v => v.Id).ToList();

        var overrides = await _db.Set<EnvironmentVariableOverride>()
            .Where(o => variableIds.Contains(o.WorkspaceVariableId))
            .ToListAsync(ct);

        return BuildOverrideViews(overrides, sensitiveByVarId);
    }

    /// <summary>
    /// Pure projection logic (no I/O): projects overrides for API display, masking the value of any
    /// override whose own sensitive flag OR whose base variable's sensitive flag is set (Requirement 9.6).
    /// </summary>
    public static List<EnvironmentOverrideView> BuildOverrideViews(
        IReadOnlyCollection<EnvironmentVariableOverride> overrides,
        IReadOnlyDictionary<Guid, bool> sensitiveByVarId)
        => overrides
            .Select(o => ToView(o, IsSensitive(o, sensitiveByVarId)))
            .ToList();

    private static bool IsSensitive(EnvironmentVariableOverride ov, IReadOnlyDictionary<Guid, bool> sensitiveByVarId)
        => ov.IsSensitive || (sensitiveByVarId.TryGetValue(ov.WorkspaceVariableId, out var s) && s);

    private static EnvironmentOverrideView ToView(EnvironmentVariableOverride ov, bool sensitive)
        => new(
            ov.Id,
            ov.WorkspaceVariableId,
            ov.EnvironmentTier,
            sensitive ? MaskedValue : ov.Value,
            sensitive);

    // --- CRUD for environment variable overrides (Requirements 9.3, 9.4, 9.5) ---

    /// <summary>
    /// Returns the set of environment tiers for which overrides may be created on a workspace: the
    /// workspace's own tier, plus the tiers of any workspaces linked via the promotion pipeline
    /// (following <see cref="WorkspaceEntity.PromotionTargetWorkspaceId"/>). Used to enforce
    /// Requirement 9.4.
    /// </summary>
    public async Task<HashSet<string>> GetAllowedTiersAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<Guid>();
        Guid? current = workspaceId;

        // Follow the promotion chain (dev → staging → production) collecting each linked tier.
        while (current is { } id && visited.Add(id))
        {
            var ws = await _db.Workspaces
                .AsNoTracking()
                .FirstOrDefaultAsync(w => w.Id == id, ct);
            if (ws is null) break;

            allowed.Add(EnvironmentTiers.Normalize(ws.EnvironmentTier));
            current = ws.PromotionTargetWorkspaceId;
        }

        return allowed;
    }

    /// <summary>
    /// Creates a new environment variable override for a workspace variable. Enforces:
    /// the tier is one of the three supported tiers (Requirement 6.1); the variable belongs to the
    /// workspace; the tier matches the workspace tier or a linked promotion tier (Requirement 9.4);
    /// and no override already exists for the same variable/tier combination.
    /// </summary>
    public async Task<EnvironmentOverrideView> CreateOverrideAsync(
        Guid workspaceId, Guid variableId, string environmentTier, string value, CancellationToken ct = default)
    {
        var variable = await GetVariableForWorkspaceAsync(workspaceId, variableId, ct);
        var tier = ValidateTier(workspaceId, environmentTier, await GetAllowedTiersAsync(workspaceId, ct));

        var duplicate = await _db.Set<EnvironmentVariableOverride>()
            .AnyAsync(o => o.WorkspaceVariableId == variableId && o.EnvironmentTier == tier, ct);
        if (duplicate)
            throw new InvalidOperationException($"An override for tier '{tier}' already exists for this variable.");

        var now = DateTime.UtcNow;
        var entity = new EnvironmentVariableOverride
        {
            Id = Guid.NewGuid(),
            WorkspaceVariableId = variableId,
            EnvironmentTier = tier,
            Value = value,
            // Overrides inherit the base variable's sensitivity, and may also be flagged sensitive
            // themselves. Either way sensitive values are masked in responses (Requirement 9.6).
            IsSensitive = variable.Sensitive,
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.Set<EnvironmentVariableOverride>().Add(entity);
        await _db.SaveChangesAsync(ct);

        return ToView(entity, entity.IsSensitive || variable.Sensitive);
    }

    /// <summary>Updates the value of an existing environment variable override.</summary>
    public async Task<EnvironmentOverrideView> UpdateOverrideAsync(
        Guid workspaceId, Guid variableId, Guid overrideId, string value, CancellationToken ct = default)
    {
        var variable = await GetVariableForWorkspaceAsync(workspaceId, variableId, ct);

        var entity = await _db.Set<EnvironmentVariableOverride>()
            .FirstOrDefaultAsync(o => o.Id == overrideId && o.WorkspaceVariableId == variableId, ct)
            ?? throw new KeyNotFoundException("Override not found.");

        entity.Value = value;
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return ToView(entity, entity.IsSensitive || variable.Sensitive);
    }

    /// <summary>Deletes an environment variable override.</summary>
    public async Task DeleteOverrideAsync(Guid workspaceId, Guid variableId, Guid overrideId, CancellationToken ct = default)
    {
        // Ensure the variable is actually part of the workspace before deleting a nested override.
        await GetVariableForWorkspaceAsync(workspaceId, variableId, ct);

        var entity = await _db.Set<EnvironmentVariableOverride>()
            .FirstOrDefaultAsync(o => o.Id == overrideId && o.WorkspaceVariableId == variableId, ct)
            ?? throw new KeyNotFoundException("Override not found.");

        _db.Set<EnvironmentVariableOverride>().Remove(entity);
        await _db.SaveChangesAsync(ct);
    }

    private async Task<WorkspaceVariable> GetVariableForWorkspaceAsync(Guid workspaceId, Guid variableId, CancellationToken ct)
        => await _db.WorkspaceVariables
            .FirstOrDefaultAsync(v => v.Id == variableId && v.WorkspaceId == workspaceId, ct)
            ?? throw new KeyNotFoundException("Workspace variable not found.");

    /// <summary>
    /// Validates that <paramref name="tier"/> is a supported tier and is permitted for the workspace
    /// (its own tier or a linked promotion tier). Returns the normalized tier.
    /// </summary>
    public static string ValidateTier(Guid workspaceId, string tier, IReadOnlySet<string> allowedTiers)
    {
        if (!EnvironmentTiers.IsValid(tier))
            throw new InvalidOperationException($"Environment tier must be one of: {string.Join(", ", EnvironmentTiers.All)}");

        var normalized = EnvironmentTiers.Normalize(tier);
        if (!allowedTiers.Contains(normalized))
        {
            throw new InvalidOperationException(
                $"Environment tier '{normalized}' does not match the workspace tier or any linked promotion workspace tier. Allowed: {string.Join(", ", allowedTiers)}");
        }

        return normalized;
    }
}

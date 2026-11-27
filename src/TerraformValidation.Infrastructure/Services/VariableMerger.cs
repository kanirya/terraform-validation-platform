using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class VariableMerger : IVariableMerger
{
    private readonly PlatformDbContext _db;
    private readonly IVariableSetService _variableSetService;

    public VariableMerger(PlatformDbContext db, IVariableSetService variableSetService)
    {
        _db = db;
        _variableSetService = variableSetService;
    }

    public async Task<MergedVariables> MergeForRunAsync(Guid workspaceId, Guid orgId, CancellationToken ct = default)
    {
        // 0. Determine the workspace environment tier so tier-specific overrides can be applied.
        var environmentTier = await _db.Workspaces
            .Where(w => w.Id == workspaceId)
            .Select(w => w.EnvironmentTier)
            .FirstOrDefaultAsync(ct) ?? "development";

        // 1. Get workspace variables from DB. AsNoTracking is required: tier overrides are applied
        //    to these objects in memory below, and a tracked entity would write the override value
        //    back into the base variable on the next SaveChanges in this scope.
        var workspaceVars = await _db.WorkspaceVariables
            .AsNoTracking()
            .Where(v => v.WorkspaceId == workspaceId)
            .ToListAsync(ct);

        // 1a. Apply tier-specific environment variable overrides on top of the base workspace
        //     variables. When no override exists for the current tier, the base value is retained
        //     (fallback). Overridden variable ids are tracked for accurate audit source reporting.
        var overriddenVarIds = await ApplyEnvironmentOverridesAsync(workspaceVars, environmentTier, ct);

        // 2. Get applicable variable sets (global + assigned) via IVariableSetService
        var applicableSets = await _variableSetService.GetApplicableForWorkspaceAsync(workspaceId, orgId, ct);

        // Separate into global and workspace-specific sets, each ordered alphabetically by name
        var globalSets = applicableSets
            .Where(s => s.Scope == "global")
            .OrderBy(s => s.Name)
            .ToList();

        var workspaceSpecificSets = applicableSets
            .Where(s => s.Scope == "workspace-specific")
            .OrderBy(s => s.Name)
            .ToList();

        // 3. Build merged dictionaries with precedence:
        //    workspace vars > workspace-specific sets (alpha) > global sets (alpha)
        var mergedTerraform = new Dictionary<string, string>();
        var mergedEnvironment = new Dictionary<string, string>();
        var auditSources = new List<VariableSource>();
        // Sensitivity is tracked per key and category ("terraform:db_password" / "environment:AWS_SECRET_ACCESS_KEY")
        // so that a higher-precedence non-sensitive value correctly replaces a sensitive one.
        var sensitiveByKey = new Dictionary<string, bool>(StringComparer.Ordinal);

        void Add(string category, string key, string value, bool sensitive)
        {
            var dict = GetDictionaryForCategory(category, mergedTerraform, mergedEnvironment);
            dict[key] = value;
            sensitiveByKey[(category == "terraform" ? "terraform:" : "environment:") + key] = sensitive;
        }

        // Start with lowest precedence: global sets (alphabetical order)
        foreach (var set in globalSets)
        {
            foreach (var variable in set.Variables)
            {
                Add(variable.Category, variable.Key, variable.Value, variable.Sensitive);
                auditSources.Add(new VariableSource(variable.Key, "global-variable-set", set.Name));
            }
        }

        // Next: workspace-specific sets (alphabetical order, overrides global)
        foreach (var set in workspaceSpecificSets)
        {
            foreach (var variable in set.Variables)
            {
                Add(variable.Category, variable.Key, variable.Value, variable.Sensitive);
                auditSources.Add(new VariableSource(variable.Key, "workspace-specific-variable-set", set.Name));
            }
        }

        // Highest precedence: workspace variables (overrides everything).
        // Values already reflect any tier-specific override applied above.
        foreach (var variable in workspaceVars)
        {
            Add(variable.Category, variable.Key, variable.Value, variable.Sensitive);

            var isOverridden = overriddenVarIds.Contains(variable.Id);
            auditSources.Add(new VariableSource(
                variable.Key,
                isOverridden ? "environment-override" : "workspace",
                isOverridden ? environmentTier : "workspace"));
        }

        var sensitiveKeys = sensitiveByKey
            .Where(kv => kv.Value)
            .Select(kv => kv.Key[(kv.Key.IndexOf(':') + 1)..])
            .ToHashSet(StringComparer.Ordinal);

        return new MergedVariables(mergedTerraform, mergedEnvironment, auditSources, sensitiveKeys);
    }

    /// <summary>
    /// Applies tier-specific <see cref="EnvironmentVariableOverride"/> values onto the supplied base
    /// workspace variables. A variable is overridden only when an override for the current
    /// <paramref name="environmentTier"/> exists; otherwise the base value is preserved (fallback).
    /// Returns the set of variable ids that were overridden.
    /// </summary>
    private async Task<HashSet<Guid>> ApplyEnvironmentOverridesAsync(
        List<WorkspaceVariable> baseVariables,
        string environmentTier,
        CancellationToken ct)
    {
        var overriddenIds = new HashSet<Guid>();
        if (baseVariables.Count == 0)
            return overriddenIds;

        var variableIds = baseVariables.Select(v => v.Id).ToList();

        var overrides = await _db.Set<EnvironmentVariableOverride>()
            .Where(o => variableIds.Contains(o.WorkspaceVariableId) && o.EnvironmentTier == environmentTier)
            .ToListAsync(ct);

        if (overrides.Count == 0)
            return overriddenIds;

        var overridesByVarId = overrides.ToDictionary(o => o.WorkspaceVariableId);

        foreach (var variable in baseVariables)
        {
            if (overridesByVarId.TryGetValue(variable.Id, out var ov))
            {
                // Tier-specific override takes precedence over the base value.
                variable.Value = ov.Value;
                // Preserve sensitivity: an override is sensitive if either the base variable or the
                // override itself is flagged sensitive.
                variable.Sensitive = variable.Sensitive || ov.IsSensitive;
                overriddenIds.Add(variable.Id);
            }
            // else: no override for this tier -> base value retained (fallback).
        }

        return overriddenIds;
    }

    private static Dictionary<string, string> GetDictionaryForCategory(
        string category,
        Dictionary<string, string> terraformVars,
        Dictionary<string, string> environmentVars)
    {
        return category == "terraform" ? terraformVars : environmentVars;
    }
}

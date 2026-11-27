using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Finds the workspace for an invocation and resolves its variables (variable sets, workspace
/// variables and environment overrides, through <see cref="IVariableMerger"/>), so plan, apply,
/// destroy and the AI agent all run Terraform with the same inputs.
/// </summary>
public static class ExecutionVariableResolver
{
    public static async Task<WorkspaceEntity?> FindWorkspaceAsync(
        PlatformDbContext db, Guid? workspaceId, string? sourceDir, CancellationToken ct)
    {
        if (workspaceId is { } id)
            return await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct);
        if (string.IsNullOrWhiteSpace(sourceDir))
            return null;

        // Older runs carry only a directory. When several workspaces share it, prefer one with variables.
        var matches = await db.Workspaces.AsNoTracking()
            .Where(w => w.TerraformDirectoryPath == sourceDir)
            .ToListAsync(ct);
        if (matches.Count <= 1) return matches.FirstOrDefault();
        foreach (var ws in matches)
            if (await db.WorkspaceVariables.AnyAsync(v => v.WorkspaceId == ws.Id, ct))
                return ws;
        return matches[0];
    }

    public static async Task<ExecutionVariables> ResolveAsync(
        IVariableMerger merger, WorkspaceEntity? workspace, CancellationToken ct)
    {
        if (workspace is null) return ExecutionVariables.Empty;
        var merged = await merger.MergeForRunAsync(workspace.Id, workspace.OrganizationId ?? Guid.Empty, ct);
        return ExecutionEnvironmentBuilder.FromMerged(merged);
    }
}

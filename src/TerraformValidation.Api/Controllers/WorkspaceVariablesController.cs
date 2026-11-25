// Permission enforcement: handled by DeploymentModeMiddleware (local mode sets admin identity)
// and OrgScopeMiddleware (org context). In cloud mode, use ControllerPermissionExtensions for checks.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/workspaces/{workspaceId:guid}/variables")]
public class WorkspaceVariablesController : ControllerBase
{
    private readonly PlatformDbContext _db;
    private readonly EnvironmentVariableOverrideService _overrides;

    public WorkspaceVariablesController(PlatformDbContext db, EnvironmentVariableOverrideService overrides)
    {
        _db = db;
        _overrides = overrides;
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> List(Guid workspaceId, CancellationToken ct)
    {
        var vars = await _db.WorkspaceVariables
            .Where(v => v.WorkspaceId == workspaceId)
            .OrderBy(v => v.Category).ThenBy(v => v.Key)
            .ToListAsync(ct);

        // Mask sensitive values
        var result = vars.Select(v => new
        {
            v.Id, v.WorkspaceId, v.Key,
            Value = v.Sensitive ? "***SENSITIVE***" : v.Value,
            v.Description, v.Category, v.Sensitive,
            v.CreatedAt, v.UpdatedAt
        });

        return Ok(result);
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "variables" })]
    public async Task<IActionResult> Create(Guid workspaceId, [FromBody] CreateVariableRequest request, CancellationToken ct)
    {
        // Check workspace exists
        var ws = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (ws is null) return NotFound(new { error = new { code = "NOT_FOUND", message = "Workspace not found" } });

        // Check for duplicate key
        var exists = await _db.WorkspaceVariables
            .AnyAsync(v => v.WorkspaceId == workspaceId && v.Key == request.Key, ct);
        if (exists) return BadRequest(new { error = new { code = "DUPLICATE", message = $"Variable '{request.Key}' already exists" } });

        var variable = new WorkspaceVariable
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Key = request.Key,
            Value = request.Value,
            Description = request.Description,
            Category = request.Category ?? "environment",
            Sensitive = request.Sensitive,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        _db.WorkspaceVariables.Add(variable);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(List), new { workspaceId }, new
        {
            variable.Id, variable.WorkspaceId, variable.Key,
            Value = variable.Sensitive ? "***SENSITIVE***" : variable.Value,
            variable.Description, variable.Category, variable.Sensitive,
            variable.CreatedAt, variable.UpdatedAt
        });
    }

    [HttpPut("{variableId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "variables" })]
    public async Task<IActionResult> Update(Guid workspaceId, Guid variableId, [FromBody] UpdateVariableRequest request, CancellationToken ct)
    {
        var variable = await _db.WorkspaceVariables
            .FirstOrDefaultAsync(v => v.Id == variableId && v.WorkspaceId == workspaceId, ct);
        if (variable is null) return NotFound();

        if (request.Value is not null) variable.Value = request.Value;
        if (request.Description is not null) variable.Description = request.Description;
        if (request.Sensitive.HasValue) variable.Sensitive = request.Sensitive.Value;
        variable.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        return Ok(new
        {
            variable.Id, variable.WorkspaceId, variable.Key,
            Value = variable.Sensitive ? "***SENSITIVE***" : variable.Value,
            variable.Description, variable.Category, variable.Sensitive,
            variable.CreatedAt, variable.UpdatedAt
        });
    }

    [HttpDelete("{variableId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "variables" })]
    public async Task<IActionResult> Delete(Guid workspaceId, Guid variableId, CancellationToken ct)
    {
        var variable = await _db.WorkspaceVariables
            .FirstOrDefaultAsync(v => v.Id == variableId && v.WorkspaceId == workspaceId, ct);
        if (variable is null) return NotFound();

        _db.WorkspaceVariables.Remove(variable);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // --- Environment variable overrides (Requirement 9.5: CRUD nested under workspace variables) ---

    /// <summary>List all environment variable overrides for a workspace (sensitive values masked).</summary>
    [HttpGet("overrides")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListOverrides(Guid workspaceId, CancellationToken ct)
    {
        var ws = await _db.Workspaces.AnyAsync(w => w.Id == workspaceId, ct);
        if (!ws) return NotFound(new { error = new { code = "NOT_FOUND", message = "Workspace not found" } });

        var views = await _overrides.GetOverridesForDisplayAsync(workspaceId, ct);
        return Ok(views);
    }

    /// <summary>Create an environment variable override for a specific workspace variable.</summary>
    [HttpPost("{variableId:guid}/overrides")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "variables" })]
    public async Task<IActionResult> CreateOverride(Guid workspaceId, Guid variableId, [FromBody] CreateOverrideRequest request, CancellationToken ct)
    {
        try
        {
            var view = await _overrides.CreateOverrideAsync(workspaceId, variableId, request.EnvironmentTier, request.Value, ct);
            return CreatedAtAction(nameof(ListOverrides), new { workspaceId }, view);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = new { code = "NOT_FOUND", message = ex.Message } }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = new { code = "VALIDATION_ERROR", message = ex.Message } }); }
    }

    /// <summary>Update the value of an existing environment variable override.</summary>
    [HttpPut("{variableId:guid}/overrides/{overrideId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "variables" })]
    public async Task<IActionResult> UpdateOverride(Guid workspaceId, Guid variableId, Guid overrideId, [FromBody] UpdateOverrideRequest request, CancellationToken ct)
    {
        try
        {
            var view = await _overrides.UpdateOverrideAsync(workspaceId, variableId, overrideId, request.Value, ct);
            return Ok(view);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = new { code = "NOT_FOUND", message = ex.Message } }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = new { code = "VALIDATION_ERROR", message = ex.Message } }); }
    }

    /// <summary>Delete an environment variable override.</summary>
    [HttpDelete("{variableId:guid}/overrides/{overrideId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "variables" })]
    public async Task<IActionResult> DeleteOverride(Guid workspaceId, Guid variableId, Guid overrideId, CancellationToken ct)
    {
        try
        {
            await _overrides.DeleteOverrideAsync(workspaceId, variableId, overrideId, ct);
            return NoContent();
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = new { code = "NOT_FOUND", message = ex.Message } }); }
    }
}

public record CreateVariableRequest(string Key, string Value, string? Description, string? Category, bool Sensitive = false);
public record UpdateVariableRequest(string? Value, string? Description, bool? Sensitive);
public record CreateOverrideRequest(string EnvironmentTier, string Value);
public record UpdateOverrideRequest(string Value);

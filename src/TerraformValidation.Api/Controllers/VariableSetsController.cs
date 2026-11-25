using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Auditing;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/variable-sets")]
public class VariableSetsController : ControllerBase
{
    private readonly IVariableSetService _variableSetService;
    private readonly IAuditLogger _auditLogger;

    public VariableSetsController(IVariableSetService variableSetService, IAuditLogger auditLogger)
    {
        _variableSetService = variableSetService;
        _auditLogger = auditLogger;
    }

    /// <summary>
    /// List variable sets by organization.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var orgId = GetOrgId();
        if (orgId == Guid.Empty)
            return BadRequest(new { error = "Organization context required" });

        var sets = await _variableSetService.ListByOrgAsync(orgId, ct);
        var response = sets.Select(MapToResponse).ToList();
        return Ok(response);
    }

    /// <summary>
    /// Create a new variable set.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Create([FromBody] CreateVariableSetRequest request, CancellationToken ct)
    {
        var orgId = GetOrgId();
        if (orgId == Guid.Empty)
            return BadRequest(new { error = "Organization context required" });

        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Name is required" });

        var set = await _variableSetService.CreateAsync(
            orgId, request.Name, request.Description, request.Scope ?? "workspace-specific", ct);

        // Add initial variables if provided
        if (request.Variables is not null)
        {
            foreach (var v in request.Variables)
            {
                await _variableSetService.AddVariableAsync(
                    set.Id, v.Key, v.Value, v.Description, v.Category ?? "environment", v.Sensitive, ct);
            }
            // Re-fetch to include variables
            set = (await _variableSetService.GetByIdAsync(set.Id, ct))!;
        }

        return CreatedAtAction(nameof(GetById), new { id = set.Id }, MapToResponse(set));
    }

    /// <summary>
    /// Get a variable set with variables and assignments (sensitive values masked).
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var set = await _variableSetService.GetByIdAsync(id, ct);
        if (set is null)
            return NotFound(new { error = "Resource not found" });

        return Ok(MapToResponse(set));
    }

    /// <summary>
    /// Update variable set name, description, scope.
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateVariableSetRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Name is required" });

        var set = await _variableSetService.UpdateAsync(
            id, request.Name, request.Description, request.Scope ?? "workspace-specific", ct);

        return Ok(MapToResponse(set));
    }

    /// <summary>
    /// Delete a variable set (admin only).
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await _variableSetService.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// Add a variable to a variable set.
    /// </summary>
    [HttpPost("{id:guid}/variables")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> AddVariable(Guid id, [FromBody] CreateVariableSetVariableRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Key))
            return BadRequest(new { error = "Key is required" });

        var variable = await _variableSetService.AddVariableAsync(
            id, request.Key, request.Value, request.Description, request.Category ?? "environment", request.Sensitive, ct);

        await LogVariableChangeAsync("variable.created", id, variable.Id, request.Key, ct);

        return CreatedAtAction(nameof(GetById), new { id }, MapVariableResponse(variable));
    }

    /// <summary>
    /// Update a variable in a variable set.
    /// </summary>
    [HttpPut("{id:guid}/variables/{varId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> UpdateVariable(Guid id, Guid varId, [FromBody] UpdateVariableSetVariableRequest request, CancellationToken ct)
    {
        var variable = await _variableSetService.UpdateVariableAsync(
            id, varId, request.Value, request.Description, request.Sensitive, ct);

        await LogVariableChangeAsync("variable.updated", id, variable.Id, variable.Key, ct);

        return Ok(MapVariableResponse(variable));
    }

    /// <summary>
    /// Remove a variable from a variable set.
    /// </summary>
    [HttpDelete("{id:guid}/variables/{varId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> RemoveVariable(Guid id, Guid varId, CancellationToken ct)
    {
        await _variableSetService.RemoveVariableAsync(id, varId, ct);

        await LogVariableChangeAsync("variable.deleted", id, varId, null, ct);

        return NoContent();
    }

    /// <summary>
    /// Assign a workspace to a variable set.
    /// </summary>
    [HttpPost("{id:guid}/workspaces")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> AssignWorkspace(Guid id, [FromBody] AssignVariableSetWorkspaceRequest request, CancellationToken ct)
    {
        await _variableSetService.AssignWorkspaceAsync(id, request.WorkspaceId, ct);
        return Ok(new { message = "Workspace assigned" });
    }

    /// <summary>
    /// Unassign a workspace from a variable set.
    /// </summary>
    [HttpDelete("{id:guid}/workspaces/{workspaceId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> UnassignWorkspace(Guid id, Guid workspaceId, CancellationToken ct)
    {
        await _variableSetService.UnassignWorkspaceAsync(id, workspaceId, ct);
        return NoContent();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Records an auditable variable-change event (Requirement 23.1). The entry is scoped to the
    /// variable set and carries the request actor and organization; the central audit logger
    /// queues it for external export.
    /// </summary>
    private async Task LogVariableChangeAsync(string operation, Guid setId, Guid variableId, string? key, CancellationToken ct)
    {
        var orgId = GetOrgId();
        var details = new Dictionary<string, object> { ["variableSetId"] = setId };
        if (!string.IsNullOrEmpty(key))
            details["key"] = key;

        await _auditLogger.LogAsync(this.BuildAuditEntry(
            operation: operation,
            outcome: "success",
            resourceType: "variable",
            resourceId: variableId.ToString(),
            organizationId: orgId == Guid.Empty ? null : orgId,
            details: details), ct);
    }

    private Guid GetOrgId()
    {
        // Try X-Organization-Id header first, then OrgId from middleware context
        if (Request.Headers.TryGetValue("X-Organization-Id", out var orgHeader) &&
            Guid.TryParse(orgHeader.FirstOrDefault(), out var headerOrgId))
        {
            return headerOrgId;
        }

        if (HttpContext.Items.TryGetValue("OrgId", out var orgItem) && orgItem is Guid contextOrgId)
        {
            return contextOrgId;
        }

        return Guid.Empty;
    }

    private static object MapToResponse(VariableSet set) => new
    {
        id = set.Id,
        organizationId = set.OrganizationId,
        name = set.Name,
        description = set.Description,
        scope = set.Scope,
        createdAt = set.CreatedAt,
        updatedAt = set.UpdatedAt,
        variables = set.Variables?.Select(MapVariableResponse).ToList() ?? new List<object>(),
        workspaceAssignments = set.WorkspaceAssignments?.Select(a => a.WorkspaceId).ToList() ?? new List<Guid>()
    };

    private static object MapVariableResponse(VariableSetVariable v) => new
    {
        id = v.Id,
        key = v.Key,
        value = v.Sensitive ? "***" : v.Value,
        description = v.Description,
        category = v.Category,
        sensitive = v.Sensitive,
        createdAt = v.CreatedAt,
        updatedAt = v.UpdatedAt
    };
}

// -----------------------------------------------------------------------
// Request DTOs
// -----------------------------------------------------------------------

public record CreateVariableSetRequest(
    string Name,
    string? Description = null,
    string? Scope = "workspace-specific",
    List<CreateVariableSetVariableRequest>? Variables = null);

public record UpdateVariableSetRequest(
    string Name,
    string? Description = null,
    string? Scope = "workspace-specific");

public record CreateVariableSetVariableRequest(
    string Key,
    string Value,
    string? Description = null,
    string? Category = "environment",
    bool Sensitive = false);

public record UpdateVariableSetVariableRequest(
    string? Value = null,
    string? Description = null,
    bool? Sensitive = null);

public record AssignVariableSetWorkspaceRequest(Guid WorkspaceId);

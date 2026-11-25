using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public class RunTriggersController : ControllerBase
{
    private readonly IRunTriggerService _runTriggerService;

    public RunTriggersController(IRunTriggerService runTriggerService)
    {
        _runTriggerService = runTriggerService;
    }

    /// <summary>
    /// List run triggers for a workspace (both source and destination).
    /// </summary>
    [HttpGet("workspaces/{workspaceId:guid}/run-triggers")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListByWorkspace(Guid workspaceId, CancellationToken ct)
    {
        var triggers = await _runTriggerService.GetByWorkspaceAsync(workspaceId, ct);
        var response = triggers.Select(t => new
        {
            id = t.Id,
            sourceWorkspaceId = t.SourceWorkspaceId,
            destinationWorkspaceId = t.DestinationWorkspaceId,
            organizationId = t.OrganizationId,
            createdBy = t.CreatedBy,
            createdAt = t.CreatedAt
        }).ToList();

        return Ok(response);
    }

    /// <summary>
    /// Create a new run trigger.
    /// </summary>
    [HttpPost("run-triggers")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Create([FromBody] CreateRunTriggerRequest request, CancellationToken ct)
    {
        if (request.SourceWorkspaceId == request.DestinationWorkspaceId)
            return BadRequest(new { error = "Source and destination cannot be the same workspace" });

        var orgId = GetOrgId();
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "system";

        var trigger = await _runTriggerService.CreateAsync(
            request.SourceWorkspaceId, request.DestinationWorkspaceId, orgId, userId, ct);

        return CreatedAtAction(nameof(ListByWorkspace), new { workspaceId = trigger.SourceWorkspaceId }, new
        {
            id = trigger.Id,
            sourceWorkspaceId = trigger.SourceWorkspaceId,
            destinationWorkspaceId = trigger.DestinationWorkspaceId,
            organizationId = trigger.OrganizationId,
            createdBy = trigger.CreatedBy,
            createdAt = trigger.CreatedAt
        });
    }

    /// <summary>
    /// Delete a run trigger.
    /// </summary>
    [HttpDelete("run-triggers/{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await _runTriggerService.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// Get paginated execution history for a trigger.
    /// </summary>
    [HttpGet("run-triggers/{id:guid}/executions")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetExecutions(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken ct = default)
    {
        var executions = await _runTriggerService.GetExecutionsAsync(id, page, pageSize, ct);
        var response = executions.Select(e => new
        {
            id = e.Id,
            triggerId = e.TriggerId,
            sourceRunId = e.SourceRunId,
            destinationRunId = e.DestinationRunId,
            triggeredAt = e.TriggeredAt,
            status = e.Status
        }).ToList();

        return Ok(new
        {
            data = response,
            page,
            pageSize
        });
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private Guid GetOrgId()
    {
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
}

public record CreateRunTriggerRequest(Guid SourceWorkspaceId, Guid DestinationWorkspaceId);

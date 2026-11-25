using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public class DriftController : ControllerBase
{
    private readonly IDriftDetector _driftDetector;
    private readonly IDriftReportRepository _driftReportRepository;

    public DriftController(IDriftDetector driftDetector, IDriftReportRepository driftReportRepository)
    {
        _driftDetector = driftDetector;
        _driftReportRepository = driftReportRepository;
    }

    // -----------------------------------------------------------------------
    // Legacy endpoint (environment-based drift check)
    // -----------------------------------------------------------------------

    [HttpPost("drift-check")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> StartDriftCheck([FromBody] DriftCheckRequest request, CancellationToken ct)
    {
        var environment = Domain.ValueObjects.EnvironmentName.Parse(request.Environment);
        var report = await _driftDetector.DetectDriftAsync(environment, ct);
        return CreatedAtAction(nameof(GetDriftCheck), new { checkId = report.Id }, report);
    }

    [HttpGet("drift-check/{checkId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetDriftCheck(Guid checkId, CancellationToken ct)
    {
        var report = await _driftReportRepository.GetByIdAsync(checkId, ct);
        if (report is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Drift check '{checkId}' not found" } });
        return Ok(report);
    }

    // -----------------------------------------------------------------------
    // Workspace-scoped drift endpoints
    // -----------------------------------------------------------------------

    /// <summary>
    /// Get drift schedule for a workspace.
    /// </summary>
    [HttpGet("workspaces/{workspaceId:guid}/drift-schedule")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetSchedule(Guid workspaceId, CancellationToken ct)
    {
        var schedule = await _driftDetector.GetScheduleAsync(workspaceId, ct);
        if (schedule is null)
        {
            return Ok(new
            {
                workspaceId,
                enabled = false,
                intervalHours = 24,
                lastRunAt = (DateTime?)null,
                nextRunAt = (DateTime?)null
            });
        }

        return Ok(new
        {
            workspaceId = schedule.WorkspaceId,
            enabled = schedule.Enabled,
            intervalHours = schedule.IntervalHours,
            lastRunAt = schedule.LastRunAt,
            nextRunAt = schedule.NextRunAt
        });
    }

    /// <summary>
    /// Update drift schedule for a workspace.
    /// </summary>
    [HttpPut("workspaces/{workspaceId:guid}/drift-schedule")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> UpdateSchedule(Guid workspaceId, [FromBody] UpdateDriftScheduleRequest request, CancellationToken ct)
    {
        var validIntervals = new[] { 1, 6, 12, 24 };
        if (!validIntervals.Contains(request.IntervalHours))
            return BadRequest(new { error = "Interval must be 1, 6, 12, or 24 hours" });

        var schedule = await _driftDetector.UpdateScheduleAsync(workspaceId, request.Enabled, request.IntervalHours, ct);

        return Ok(new
        {
            workspaceId = schedule.WorkspaceId,
            enabled = schedule.Enabled,
            intervalHours = schedule.IntervalHours,
            lastRunAt = schedule.LastRunAt,
            nextRunAt = schedule.NextRunAt
        });
    }

    /// <summary>
    /// Trigger an immediate drift check for a workspace.
    /// </summary>
    [HttpPost("workspaces/{workspaceId:guid}/drift-check")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> TriggerCheck(Guid workspaceId, CancellationToken ct)
    {
        var report = await _driftDetector.TriggerCheckAsync(workspaceId, ct);
        return Ok(new
        {
            id = report.Id,
            workspaceId = report.WorkspaceId,
            status = report.Status,
            totalResources = report.TotalResources,
            driftCount = report.DriftCount,
            driftedResources = report.DriftedResourcesJson,
            detectedAt = report.DetectedAt,
            errorMessage = report.ErrorMessage
        });
    }

    /// <summary>
    /// Get paginated drift reports for a workspace.
    /// </summary>
    [HttpGet("workspaces/{workspaceId:guid}/drift-reports")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetReports(Guid workspaceId, [FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken ct = default)
    {
        var reports = await _driftDetector.GetReportsAsync(workspaceId, page, pageSize, ct);
        return Ok(new
        {
            data = reports.Select(r => new
            {
                id = r.Id,
                workspaceId = r.WorkspaceId,
                status = r.Status,
                totalResources = r.TotalResources,
                driftCount = r.DriftCount,
                detectedAt = r.DetectedAt,
                errorMessage = r.ErrorMessage
            }),
            page,
            pageSize
        });
    }

    /// <summary>
    /// Get a single drift report.
    /// </summary>
    [HttpGet("workspaces/{workspaceId:guid}/drift-reports/{reportId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetReport(Guid workspaceId, Guid reportId, CancellationToken ct)
    {
        var report = await _driftReportRepository.GetByIdAsync(reportId, ct);
        if (report is null || report.WorkspaceId != workspaceId)
            return NotFound(new { error = "Resource not found" });

        return Ok(new
        {
            id = report.Id,
            workspaceId = report.WorkspaceId,
            status = report.Status,
            totalResources = report.TotalResources,
            driftCount = report.DriftCount,
            driftedResources = report.DriftedResourcesJson,
            detectedAt = report.DetectedAt,
            errorMessage = report.ErrorMessage
        });
    }
}

public record DriftCheckRequest(string Environment);
public record UpdateDriftScheduleRequest(bool Enabled, int IntervalHours);

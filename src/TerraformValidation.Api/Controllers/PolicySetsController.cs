using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Api.Auditing;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public class PolicySetsController : ControllerBase
{
    private readonly IPolicySetRepository _policySetRepo;
    private readonly IPolicyEvaluationRepository _evalRepo;
    private readonly IPolicyEngine _policyEngine;
    private readonly IPipelineOrchestrator _orchestrator;
    private readonly IAuditLogger _auditLogger;

    public PolicySetsController(
        IPolicySetRepository policySetRepo,
        IPolicyEvaluationRepository evalRepo,
        IPolicyEngine policyEngine,
        IPipelineOrchestrator orchestrator,
        IAuditLogger auditLogger)
    {
        _policySetRepo = policySetRepo;
        _evalRepo = evalRepo;
        _policyEngine = policyEngine;
        _orchestrator = orchestrator;
        _auditLogger = auditLogger;
    }

    [HttpGet("policy-sets")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> List([FromQuery] Guid orgId, CancellationToken ct)
    {
        var sets = await _policySetRepo.GetByOrgAsync(orgId, ct);
        var response = sets.Select(MapToResponse).ToList();
        return Ok(response);
    }

    [HttpGet("policy-sets/{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var set = await _policySetRepo.GetByIdAsync(id, ct);
        if (set is null) return NotFound(new { error = "Policy set not found" });
        return Ok(MapToResponse(set));
    }

    [HttpPost("policy-sets")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Create([FromBody] CreatePolicySetRequest request, CancellationToken ct)
    {
        var policySet = new PolicySet
        {
            Id = Guid.NewGuid(),
            OrganizationId = request.OrganizationId,
            Name = request.Name,
            Description = request.Description,
            IsEnabled = true,
            ScopeType = Enum.TryParse<PolicyScopeType>(request.ScopeType, true, out var scope)
                ? scope : PolicyScopeType.Organization,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            Rules = request.Rules.Select((r, i) => new PolicyRule
            {
                Id = Guid.NewGuid(),
                Name = r.Name,
                Description = r.Description,
                Severity = Enum.TryParse<PolicySeverity>(r.Severity.Replace("-", ""), true, out var sev)
                    ? sev : PolicySeverity.Advisory,
                ConditionType = r.ConditionType,
                ConditionParams = r.ConditionParams is JsonElement je
                    ? je.GetRawText()
                    : JsonSerializer.Serialize(r.ConditionParams),
                SortOrder = i
            }).ToList(),
            WorkspaceAssignments = (request.WorkspaceIds ?? new List<Guid>())
                .Select(wId => new PolicySetWorkspace { WorkspaceId = wId }).ToList()
        };

        await _policySetRepo.CreateAsync(policySet, ct);

        // Auditable event: policy created (Requirement 23.1).
        await _auditLogger.LogAsync(this.BuildAuditEntry(
            operation: "policy.created",
            outcome: "success",
            resourceType: "policy-set",
            resourceId: policySet.Id.ToString(),
            organizationId: policySet.OrganizationId), ct);

        return CreatedAtAction(nameof(GetById), new { id = policySet.Id }, MapToResponse(policySet));
    }

    [HttpPut("policy-sets/{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CreatePolicySetRequest request, CancellationToken ct)
    {
        var existing = await _policySetRepo.GetByIdAsync(id, ct);
        if (existing is null) return NotFound(new { error = "Policy set not found" });

        existing.Name = request.Name;
        existing.Description = request.Description;
        existing.ScopeType = Enum.TryParse<PolicyScopeType>(request.ScopeType, true, out var scope)
            ? scope : PolicyScopeType.Organization;
        existing.UpdatedAt = DateTime.UtcNow;

        // Build new rules list (repository handles removing old ones)
        existing.Rules = request.Rules.Select((r, i) => new PolicyRule
        {
            Id = Guid.NewGuid(),
            PolicySetId = id,
            Name = r.Name,
            Description = r.Description,
            Severity = Enum.TryParse<PolicySeverity>(r.Severity.Replace("-", ""), true, out var sev)
                ? sev : PolicySeverity.Advisory,
            ConditionType = r.ConditionType,
            ConditionParams = r.ConditionParams is JsonElement je
                ? je.GetRawText()
                : JsonSerializer.Serialize(r.ConditionParams),
            SortOrder = i
        }).ToList();

        // Build new workspace assignments list
        existing.WorkspaceAssignments = (request.WorkspaceIds ?? new List<Guid>())
            .Select(wId => new PolicySetWorkspace
            {
                PolicySetId = id,
                WorkspaceId = wId
            }).ToList();

        await _policySetRepo.UpdateAsync(existing, ct);

        // Auditable event: policy updated (Requirement 23.1).
        await _auditLogger.LogAsync(this.BuildAuditEntry(
            operation: "policy.updated",
            outcome: "success",
            resourceType: "policy-set",
            resourceId: existing.Id.ToString(),
            organizationId: existing.OrganizationId), ct);

        return Ok(MapToResponse(existing));
    }

    [HttpDelete("policy-sets/{id:guid}")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var existing = await _policySetRepo.GetByIdAsync(id, ct);
        await _policySetRepo.DeleteAsync(id, ct);

        // Auditable event: policy deleted (Requirement 23.1).
        await _auditLogger.LogAsync(this.BuildAuditEntry(
            operation: "policy.deleted",
            outcome: "success",
            resourceType: "policy-set",
            resourceId: id.ToString(),
            organizationId: existing?.OrganizationId), ct);

        return NoContent();
    }

    [HttpPost("policy-sets/{id:guid}/dry-run")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> DryRun(Guid id, [FromBody] DryRunRequest request, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(request.RunId, ct);
        if (run.PlanJson is null)
            return BadRequest(new { error = "Plan JSON not available for this run" });

        using var planDoc = JsonDocument.Parse(run.PlanJson);
        var result = await _policyEngine.DryRunAsync(id, planDoc, null, ct);

        return Ok(new
        {
            overallStatus = result.OverallStatus,
            totalRules = result.TotalRules,
            passed = result.PassedCount,
            advisoryFailed = result.FailedAdvisoryCount,
            softMandatoryFailed = result.FailedSoftMandatoryCount,
            hardMandatoryFailed = result.FailedHardMandatoryCount,
            ruleEvaluations = result.RuleEvaluations.Select(r => new
            {
                policySetId = r.PolicySetId,
                policySetName = r.PolicySetName,
                ruleId = r.RuleId,
                ruleName = r.RuleName,
                conditionType = r.ConditionType,
                severity = r.Severity,
                passed = r.Passed,
                violationResource = r.ViolationResource,
                violationDescription = r.ViolationDescription
            })
        });
    }

    [HttpGet("runs/{runId:guid}/policy-results")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetPolicyResults(Guid runId, CancellationToken ct)
    {
        var evaluation = await _evalRepo.GetByRunIdAsync(runId, ct);
        if (evaluation is null)
            return Ok(new { message = "No policy evaluation found for this run" });

        return Ok(MapToEvaluationResponse(evaluation));
    }

    [HttpPost("runs/{runId:guid}/policy-override")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Override(Guid runId, [FromBody] PolicyOverrideRequest? request, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);
        if (run.Status != RunStatus.PolicyOverrideRequired && run.Status != RunStatus.PolicyFailed)
            return BadRequest(new { error = "Run is not in a policy-blocked status" });

        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "admin";
        await _evalRepo.UpdateOverrideAsync(runId, userId, ct);

        // Update run status to Success to allow apply
        run.Status = RunStatus.Success;
        run.UpdatedAt = DateTime.UtcNow;
        var db = HttpContext.RequestServices.GetRequiredService<Infrastructure.Persistence.PlatformDbContext>();
        db.Runs.Update(run);
        await db.SaveChangesAsync(ct);

        return Ok(new { status = "overridden", overrideBy = userId, overrideAt = DateTime.UtcNow });
    }

    [HttpPost("runs/{runId:guid}/discard")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> DiscardRun(Guid runId, CancellationToken ct)
    {
        var db = HttpContext.RequestServices.GetRequiredService<Infrastructure.Persistence.PlatformDbContext>();
        var run = await _orchestrator.GetRunAsync(runId, ct);

        // Set run to cancelled
        run.Status = RunStatus.Cancelled;
        run.UpdatedAt = DateTime.UtcNow;
        run.CompletedAt = DateTime.UtcNow;
        db.Runs.Update(run);

        // Unlock the workspace if it's locked by this run
        var workspace = await db.Workspaces
            .FirstOrDefaultAsync(w => w.LockedBy == runId.ToString(), ct);
        if (workspace is not null)
        {
            workspace.IsLocked = false;
            workspace.LockedBy = null;
            workspace.LockedAt = null;
            workspace.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return Ok(new { status = "discarded", runId });
    }

    // -----------------------------------------------------------------------
    // Mapping helpers
    // -----------------------------------------------------------------------
    private static PolicySetResponse MapToResponse(PolicySet ps) => new(
        ps.Id, ps.Name, ps.Description, ps.IsEnabled,
        ps.ScopeType.ToString(),
        ps.WorkspaceAssignments.Select(wa => wa.WorkspaceId).ToList(),
        ps.Rules.OrderBy(r => r.SortOrder).Select(r => new PolicyRuleResponse(
            r.Id, r.Name, r.Description, r.Severity.ToString(),
            r.ConditionType,
            ParseJsonOrRaw(r.ConditionParams),
            r.SortOrder)).ToList(),
        ps.CreatedAt, ps.UpdatedAt);

    private static PolicyEvaluationResponse MapToEvaluationResponse(PolicyEvaluation eval)
    {
        var results = eval.RuleResults;
        var passed = results.Count(r => r.Status == "passed");
        var advisoryFailed = results.Count(r => r.Status != "passed" && r.Severity == "Advisory");
        var softFailed = results.Count(r => r.Status != "passed" && r.Severity == "SoftMandatory");
        var hardFailed = results.Count(r => r.Status != "passed" && r.Severity == "HardMandatory");

        var groups = results
            .GroupBy(r => new { r.PolicySetId, r.PolicySetName })
            .Select(g => new PolicySetResultGroup(
                g.Key.PolicySetId,
                g.Key.PolicySetName,
                g.Select(r => new PolicyRuleResultResponse(
                    r.PolicyRuleId ?? Guid.Empty,
                    r.RuleName,
                    r.ConditionType,
                    r.Severity,
                    r.Status,
                    r.ViolationDetails is not null ? ParseJsonOrRaw(r.ViolationDetails) : null
                )).ToList()
            )).ToList();

        return new PolicyEvaluationResponse(
            eval.Id, eval.RunId, eval.OverallStatus, eval.EvaluatedAt,
            eval.OverrideBy, eval.OverrideAt,
            new PolicyResultSummary(results.Count, passed, advisoryFailed, softFailed, hardFailed),
            groups);
    }

    private static object ParseJsonOrRaw(string json)
    {
        try { return JsonSerializer.Deserialize<object>(json) ?? json; }
        catch { return json; }
    }
}

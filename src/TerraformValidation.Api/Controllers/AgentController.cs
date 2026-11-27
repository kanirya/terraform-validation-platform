using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Agent;
using TerraformValidation.Infrastructure.Auth;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// The infrastructure agent: tool-using sessions that read and edit a workspace's Terraform files,
/// run Terraform and inspect live AWS, plus the AWS watcher.
/// <list type="bullet">
/// <item>Using the agent and the watcher needs "plan" permission on the workspace. File changes,
/// imports, applies, approvals and reverts need "apply" permission.</item>
/// <item>Sessions are private to the user who created them; watcher sessions are visible to everyone
/// with access to the workspace.</item>
/// <item>Clients long-poll <c>GET sessions/{id}/events?after=N</c> for the timeline.</item>
/// </list>
/// </summary>
[ApiController]
[Route("api/v1/agent")]
[Authorize(Policy = "OperatorOrAdmin")]
public class AgentController : ControllerBase
{
    private readonly AgentRunner _runner;
    private readonly AgentWatcher _watcher;
    private readonly AgentStore _store;
    private readonly AgentEndpointResolver _endpoints;
    private readonly AgentToolbox _toolbox;
    private readonly IWorkspaceRepository _workspaces;
    private readonly WorkspaceAccessService _access;
    private readonly AgentConfig _config;
    private readonly FeatureFlagsConfig _flags;

    public AgentController(
        AgentRunner runner,
        AgentWatcher watcher,
        AgentEndpointResolver endpoints,
        AgentToolbox toolbox,
        IWorkspaceRepository workspaces,
        WorkspaceAccessService access,
        IOptions<AgentConfig> config,
        IOptions<FeatureFlagsConfig> flags)
    {
        _runner = runner;
        _watcher = watcher;
        _store = runner.Store;
        _endpoints = endpoints;
        _toolbox = toolbox;
        _workspaces = workspaces;
        _access = access;
        _config = config.Value;
        _flags = flags.Value;
    }

    // ------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------

    private static IActionResult Error(int status, string code, string message) =>
        new ObjectResult(new { error = new { code, message } }) { StatusCode = status };

    private string CurrentUserId =>
        User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value ?? "local";

    private async Task<(WorkspaceEntity? Workspace, IActionResult? Error)> LoadWorkspaceAsync(Guid id, string permission, CancellationToken ct)
    {
        var workspace = await _workspaces.GetByIdAsync(id, ct);
        if (workspace is null || !await _access.CanAccessWorkspaceAsync(User, id, "read", ct))
            return (null, Error(404, "NOT_FOUND", "Workspace not found"));
        if (!await _access.CanAccessWorkspaceAsync(User, id, permission, ct))
            return (null, Error(403, "FORBIDDEN", $"You do not have '{permission}' permission on this workspace"));
        return (workspace, null);
    }

    /// <summary>Loads a session the caller may see, after checking <paramref name="permission"/> on its workspace.</summary>
    private async Task<(AgentSession? Session, IActionResult? Error)> LoadSessionAsync(Guid id, string permission, CancellationToken ct)
    {
        var session = _store.Get(id);
        if (session is null) return (null, Error(404, "NOT_FOUND", "Session not found"));
        if (!_access.IsLocalMode && session.Source != "watcher" && session.UserId != CurrentUserId)
            return (null, Error(404, "NOT_FOUND", "Session not found"));
        var (_, error) = await LoadWorkspaceAsync(session.WorkspaceId, permission, ct);
        return error is null ? (session, null) : (null, error);
    }

    private string? ValidateTarget(string? target) =>
        AgentTargets.Normalize(target) == AgentTargets.LocalStack && !_flags.EnableLocalstack
            ? "LocalStack is disabled on this server (Platform:FeatureFlags:EnableLocalstack)."
            : null;

    private static object ToDto(AgentSession s, bool full)
    {
        lock (s)
        {
            return new
            {
                id = s.Id,
                workspaceId = s.WorkspaceId,
                title = s.Title,
                status = s.Status,
                statusMessage = s.StatusMessage,
                mode = s.Mode,
                target = s.Target,
                source = s.Source,
                canChangeFiles = s.CanChangeFiles,
                canApply = s.CanApply,
                provider = s.Provider,
                model = s.Model,
                inputTokens = s.InputTokens,
                outputTokens = s.OutputTokens,
                createdAt = s.CreatedAt,
                updatedAt = s.UpdatedAt,
                pendingApproval = s.PendingApproval,
                lastPlan = s.LastPlan is null ? null : new { s.LastPlan.Target, s.LastPlan.Summary, s.LastPlan.Creates, s.LastPlan.Updates, s.LastPlan.Destroys, s.LastPlan.CreatedAt },
                changes = s.Changes.Select(c => new { c.Id, c.Path, c.Kind, c.Diff, c.Timestamp, c.Reverted }).ToList(),
                events = full ? s.Events.ToList() : null,
                lastSeq = s.NextSeq - 1,
            };
        }
    }

    // ------------------------------------------------------------------------------------------
    // Status
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Which model the agent would use. With <paramref name="workspaceId"/> the model is resolved for that
    /// workspace's organization (its company key), after checking the caller can read the workspace.
    /// </summary>
    [HttpGet("status")]
    public async Task<IActionResult> GetStatus([FromQuery] Guid? workspaceId, CancellationToken ct)
    {
        var organizationId = OrganizationId();
        if (workspaceId is { } id)
        {
            var (workspace, error) = await LoadWorkspaceAsync(id, "read", ct);
            if (error is not null) return error;
            organizationId = workspace!.OrganizationId;
        }
        var endpoint = await _endpoints.ResolveAsync(WorkspaceAccessService.GetUserId(User), organizationId, ct);
        return Ok(new
        {
            enabled = _config.Enabled,
            configured = endpoint is not null,
            provider = endpoint?.Provider,
            model = endpoint?.Model,
            source = endpoint?.Source,
            hint = endpoint is null ? AgentEndpointResolver.NotConfiguredHint : null,
            allowRealAwsApply = _flags.AllowRealAwsApply,
            localStackEnabled = _flags.EnableLocalstack,
            maxSteps = _config.MaxSteps,
            tools = AgentToolbox.Specs.Select(t => new { t.Name, t.Description }),
        });
    }

    private Guid? OrganizationId() =>
        Guid.TryParse(User.FindFirst("org_id")?.Value, out var org) ? org : null;

    // ------------------------------------------------------------------------------------------
    // Sessions
    // ------------------------------------------------------------------------------------------

    public sealed record CreateSessionRequest(Guid WorkspaceId, string? Mode, string? Target, string? Title, string? Message);

    [HttpPost("sessions")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> CreateSession([FromBody] CreateSessionRequest request, CancellationToken ct)
    {
        if (!_config.Enabled) return Error(503, "AGENT_DISABLED", "The agent is disabled (Agent:Enabled).");
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;
        if (ValidateTarget(request.Target) is { } targetError) return Error(400, "INVALID_REQUEST", targetError);

        var canApply = await _access.CanAccessWorkspaceAsync(User, workspace!.Id, "apply", ct);
        var session = _runner.CreateSession(workspace.Id, workspace.OrganizationId, CurrentUserId, request.Mode, request.Target,
            canApply, canApply, request.Title);
        if (!string.IsNullOrWhiteSpace(request.Message))
            _runner.SendMessage(session, request.Message);
        return CreatedAtAction(nameof(GetSession), new { id = session.Id }, ToDto(session, full: true));
    }

    [HttpGet("sessions")]
    public async Task<IActionResult> ListSessions([FromQuery] Guid workspaceId, CancellationToken ct)
    {
        var (_, error) = await LoadWorkspaceAsync(workspaceId, "plan", ct);
        if (error is not null) return error;
        return Ok(_store.List(workspaceId, _access.IsLocalMode ? null : CurrentUserId));
    }

    [HttpGet("sessions/{id:guid}")]
    public async Task<IActionResult> GetSession(Guid id, CancellationToken ct)
    {
        var (session, error) = await LoadSessionAsync(id, "plan", ct);
        return error ?? Ok(ToDto(session!, full: true));
    }

    /// <summary>Long poll: returns events after <paramref name="after"/>, waiting up to <paramref name="waitSeconds"/> for new ones.</summary>
    [HttpGet("sessions/{id:guid}/events")]
    public async Task<IActionResult> GetEvents(Guid id, [FromQuery] long after = 0, [FromQuery] int waitSeconds = 0, CancellationToken ct = default)
    {
        var (session, error) = await LoadSessionAsync(id, "plan", ct);
        if (error is not null) return error;
        var events = await _runner.WaitForEventsAsync(session!, after, TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, 25)), ct);
        return Ok(ToDtoWithEvents(session!, events));
    }

    private static object ToDtoWithEvents(AgentSession s, List<AgentEvent> events)
    {
        lock (s)
        {
            return new
            {
                events,
                status = s.Status,
                statusMessage = s.StatusMessage,
                pendingApproval = s.PendingApproval,
                title = s.Title,
                mode = s.Mode,
                target = s.Target,
                provider = s.Provider,
                model = s.Model,
                inputTokens = s.InputTokens,
                outputTokens = s.OutputTokens,
                lastPlan = s.LastPlan is null ? null : new { s.LastPlan.Target, s.LastPlan.Summary, s.LastPlan.Creates, s.LastPlan.Updates, s.LastPlan.Destroys, s.LastPlan.CreatedAt },
                changes = s.Changes.Select(c => new { c.Id, c.Path, c.Kind, c.Diff, c.Timestamp, c.Reverted }).ToList(),
                lastSeq = s.NextSeq - 1,
            };
        }
    }

    public sealed record MessageRequest(string Text);

    [HttpPost("sessions/{id:guid}/messages")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> SendMessage(Guid id, [FromBody] MessageRequest request, CancellationToken ct)
    {
        if (!_config.Enabled) return Error(503, "AGENT_DISABLED", "The agent is disabled (Agent:Enabled).");
        var (session, error) = await LoadSessionAsync(id, "plan", ct);
        if (error is not null) return error;
        if (string.IsNullOrWhiteSpace(request.Text)) return Error(400, "INVALID_REQUEST", "'text' is required");
        if (request.Text.Length > 20_000) return Error(400, "INVALID_REQUEST", "The message is too long (20,000 characters at most)");

        // Permissions can change between messages; the session acts with the sender's current rights.
        var canApply = await _access.CanAccessWorkspaceAsync(User, session!.WorkspaceId, "apply", ct);
        lock (session)
        {
            session.CanChangeFiles = canApply;
            session.CanApply = canApply;
        }
        var (ok, message) = _runner.SendMessage(session, request.Text);
        return ok ? Accepted(ToDtoWithEvents(session, new())) : Error(409, "BUSY", message!);
    }

    public sealed record ApprovalRequest(bool Approve, string? Note);

    [HttpPost("sessions/{id:guid}/approvals/{approvalId}")]
    public async Task<IActionResult> ResolveApproval(Guid id, string approvalId, [FromBody] ApprovalRequest request, CancellationToken ct)
    {
        // Approving a change needs apply permission; rejecting it only needs access to the session.
        var (session, error) = await LoadSessionAsync(id, request.Approve ? "apply" : "plan", ct);
        if (error is not null) return error;
        if (request.Approve)
        {
            lock (session!)
            {
                session.CanChangeFiles = true;
                session.CanApply = true;
            }
        }
        var (ok, message) = _runner.ResolveApproval(session!, approvalId, request.Approve, request.Note);
        return ok ? Accepted(ToDtoWithEvents(session!, new())) : Error(409, "CONFLICT", message!);
    }

    [HttpPost("sessions/{id:guid}/stop")]
    public async Task<IActionResult> Stop(Guid id, CancellationToken ct)
    {
        var (session, error) = await LoadSessionAsync(id, "plan", ct);
        if (error is not null) return error;
        _runner.Stop(session!);
        return Accepted(ToDtoWithEvents(session!, new()));
    }

    public sealed record RevertRequest(bool Force);

    [HttpPost("sessions/{id:guid}/changes/{changeId}/revert")]
    public async Task<IActionResult> RevertChange(Guid id, string changeId, [FromBody] RevertRequest? request, CancellationToken ct)
    {
        var (session, error) = await LoadSessionAsync(id, "apply", ct);
        if (error is not null) return error;
        if (_runner.IsRunning(session!.Id)) return Error(409, "BUSY", "Wait for the agent to finish (or stop it) before reverting.");
        var change = session.Changes.FirstOrDefault(c => c.Id == changeId);
        if (change is null) return Error(404, "NOT_FOUND", "Change not found");

        var ctx = await _toolbox.CreateContextAsync(session, ct);
        if (ctx is null) return Error(404, "NOT_FOUND", "The workspace of this session no longer exists");
        (bool Ok, string Message) result;
        lock (session) result = _toolbox.RevertChange(ctx, change, request?.Force ?? false);
        if (!result.Ok) return Error(409, "CONFLICT", result.Message);

        // Tell the model with the next message (not now: a pending tool call may still await its result).
        lock (session)
            session.PendingNotes.Add($"the user reverted the agent's change to {change.Path}. {result.Message}");
        _runner.Emit(session, new AgentEvent { Type = "change_reverted", ChangeId = change.Id, Text = result.Message });
        return Ok(ToDtoWithEvents(session, new()));
    }

    public sealed record UpdateSessionRequest(string? Mode, string? Target, string? Title);

    [HttpPatch("sessions/{id:guid}")]
    public async Task<IActionResult> UpdateSession(Guid id, [FromBody] UpdateSessionRequest request, CancellationToken ct)
    {
        var (session, error) = await LoadSessionAsync(id, "plan", ct);
        if (error is not null) return error;
        if (_runner.IsRunning(session!.Id)) return Error(409, "BUSY", "Wait for the agent to finish (or stop it) before changing the session.");
        if (request.Target is not null && ValidateTarget(request.Target) is { } targetError) return Error(400, "INVALID_REQUEST", targetError);

        var notes = new List<string>();
        lock (session)
        {
            if (request.Mode is not null && AgentModes.Normalize(request.Mode) != session.Mode)
            {
                session.Mode = AgentModes.Normalize(request.Mode);
                notes.Add($"mode is now {session.Mode}");
            }
            if (request.Target is not null && AgentTargets.Normalize(request.Target) != session.Target)
            {
                session.Target = AgentTargets.Normalize(request.Target);
                notes.Add($"target is now {(session.Target == AgentTargets.LocalStack ? "LocalStack" : "AWS")}");
            }
            if (!string.IsNullOrWhiteSpace(request.Title)) session.Title = request.Title.Trim()[..Math.Min(80, request.Title.Trim().Length)];
            if (notes.Count > 0)
                session.PendingNotes.Add($"the user changed the session settings: {string.Join(", ", notes)}.");
        }
        if (notes.Count > 0) _runner.Emit(session, new AgentEvent { Type = "status", Text = "Session settings changed: " + string.Join(", ", notes) });
        else _store.Save(session);
        return Ok(ToDto(session, full: false));
    }

    [HttpDelete("sessions/{id:guid}")]
    public async Task<IActionResult> DeleteSession(Guid id, CancellationToken ct)
    {
        var (session, error) = await LoadSessionAsync(id, "plan", ct);
        if (error is not null) return error;
        if (_runner.IsRunning(session!.Id)) return Error(409, "BUSY", "Stop the agent before deleting the session.");
        _store.Delete(session.Id);
        return NoContent();
    }

    // ------------------------------------------------------------------------------------------
    // Watcher
    // ------------------------------------------------------------------------------------------

    [HttpGet("workspaces/{id:guid}/watch")]
    public async Task<IActionResult> GetWatch(Guid id, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(id, "plan", ct);
        if (error is not null) return error;
        var settings = _store.GetWatch(id) ?? new AgentWatchSettings
        {
            WorkspaceId = id,
            OrganizationId = workspace!.OrganizationId,
            IntervalMinutes = _config.DefaultWatchIntervalMinutes,
            Target = _flags.EnableLocalstack ? AgentTargets.LocalStack : AgentTargets.Aws,
        };
        return Ok(new { settings, checking = _watcher.IsChecking(id) });
    }

    public sealed record WatchRequest(bool Enabled, int? IntervalMinutes, string? Target, bool? CheckDrift, bool? CheckSecurity, bool? CheckCost, bool? AutoInvestigate);

    [HttpPut("workspaces/{id:guid}/watch")]
    public async Task<IActionResult> SaveWatch(Guid id, [FromBody] WatchRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(id, "plan", ct);
        if (error is not null) return error;
        if (ValidateTarget(request.Target) is { } targetError) return Error(400, "INVALID_REQUEST", targetError);

        var settings = _store.GetWatch(id) ?? new AgentWatchSettings { WorkspaceId = id, IntervalMinutes = _config.DefaultWatchIntervalMinutes };
        settings.OrganizationId = workspace!.OrganizationId;
        settings.Enabled = request.Enabled;
        settings.IntervalMinutes = Math.Clamp(request.IntervalMinutes ?? settings.IntervalMinutes, 1, 24 * 60);
        if (request.Target is not null) settings.Target = AgentTargets.Normalize(request.Target);
        settings.CheckDrift = request.CheckDrift ?? settings.CheckDrift;
        settings.CheckSecurity = request.CheckSecurity ?? settings.CheckSecurity;
        settings.CheckCost = request.CheckCost ?? settings.CheckCost;
        settings.AutoInvestigate = request.AutoInvestigate ?? settings.AutoInvestigate;
        settings.UpdatedBy = CurrentUserId;
        settings.OwnerCanApply = await _access.CanAccessWorkspaceAsync(User, id, "apply", ct);
        _store.SaveWatch(settings);
        return Ok(new { settings, checking = _watcher.IsChecking(id) });
    }

    /// <summary>Runs a watcher check now and returns the updated findings.</summary>
    [HttpPost("workspaces/{id:guid}/watch/run")]
    public async Task<IActionResult> RunWatch(Guid id, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(id, "plan", ct);
        if (error is not null) return error;
        if (_store.GetWatch(id) is null)
        {
            _store.SaveWatch(new AgentWatchSettings
            {
                WorkspaceId = id,
                OrganizationId = workspace!.OrganizationId,
                IntervalMinutes = _config.DefaultWatchIntervalMinutes,
                Target = _flags.EnableLocalstack ? AgentTargets.LocalStack : AgentTargets.Aws,
                UpdatedBy = CurrentUserId,
                OwnerCanApply = await _access.CanAccessWorkspaceAsync(User, id, "apply", ct),
            });
        }
        var check = await _watcher.RunCheckAsync(id, "manual", ct);
        if (check is null) return Error(409, "BUSY", "A check of this workspace is already running.");
        return Ok(new { check, findings = _store.GetFindings(id), settings = _store.GetWatch(id) });
    }

    [HttpGet("workspaces/{id:guid}/findings")]
    public async Task<IActionResult> GetFindings(Guid id, CancellationToken ct)
    {
        var (_, error) = await LoadWorkspaceAsync(id, "plan", ct);
        if (error is not null) return error;
        return Ok(new { findings = _store.GetFindings(id), checking = _watcher.IsChecking(id), settings = _store.GetWatch(id) });
    }

    public sealed record InvestigateRequest(string? Mode, string? Target);

    /// <summary>Starts an agent session (owned by the caller) to investigate and fix one finding.</summary>
    [HttpPost("workspaces/{id:guid}/findings/{findingId}/investigate")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> Investigate(Guid id, string findingId, [FromBody] InvestigateRequest? request, CancellationToken ct)
    {
        if (!_config.Enabled) return Error(503, "AGENT_DISABLED", "The agent is disabled (Agent:Enabled).");
        var (workspace, error) = await LoadWorkspaceAsync(id, "plan", ct);
        if (error is not null) return error;
        var stored = _store.GetFindings(id);
        var finding = stored.Findings.FirstOrDefault(f => f.Id == findingId);
        if (finding is null) return Error(404, "NOT_FOUND", "Finding not found");

        var target = request?.Target ?? _store.GetWatch(id)?.Target;
        if (ValidateTarget(target) is { } targetError) return Error(400, "INVALID_REQUEST", targetError);
        var canApply = await _access.CanAccessWorkspaceAsync(User, id, "apply", ct);
        var session = _runner.CreateSession(workspace!.Id, workspace.OrganizationId, CurrentUserId, request?.Mode ?? AgentModes.Ask, target,
            canApply, canApply, $"Fix: {finding.Title}");
        _runner.SendMessage(session, AgentRunner.InvestigationPrompt(new[] { finding }));
        finding.InvestigationSessionId = session.Id;
        _store.SaveFindings(stored);
        return Ok(ToDto(session, full: true));
    }
}

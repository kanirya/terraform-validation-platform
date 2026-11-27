using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Aws;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Agent;

/// <summary>
/// Watches the live AWS account (or LocalStack) of workspaces that enabled it: compares the state
/// with AWS, audits security and optionally cost, and keeps a list of findings that are opened when
/// a problem appears and resolved when it goes away. New drift is attributed through CloudTrail,
/// users are notified, and an agent session can be started to investigate.
/// </summary>
public sealed class AgentWatcher
{
    private readonly IServiceScopeFactory _scopes;
    private readonly AgentStore _store;
    private readonly AgentRunner _runner;
    private readonly ILogger<AgentWatcher> _logger;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _checks = new();

    public AgentWatcher(IServiceScopeFactory scopes, AgentStore store, AgentRunner runner, ILogger<AgentWatcher> logger)
    {
        _scopes = scopes;
        _store = store;
        _runner = runner;
        _logger = logger;
    }

    public bool IsChecking(Guid workspaceId) => _checks.TryGetValue(workspaceId, out var gate) && gate.CurrentCount == 0;

    /// <summary>Checks one workspace now. Returns null when a check of that workspace is already running.</summary>
    public async Task<AgentWatchCheck?> RunCheckAsync(Guid workspaceId, string trigger, CancellationToken ct)
    {
        var gate = _checks.GetOrAdd(workspaceId, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, ct)) return null;
        try
        {
            var settings = _store.GetWatch(workspaceId) ?? new AgentWatchSettings { WorkspaceId = workspaceId };
            using var orgScope = settings.OrganizationId is { } org ? OrgContextAccessor.BeginScope(org) : null;
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
            if (workspace is null)
            {
                if (settings.Enabled)
                {
                    settings.Enabled = false;
                    settings.LastStatus = "error";
                    settings.LastSummary = "The workspace no longer exists; watching was turned off.";
                    _store.SaveWatch(settings);
                }
                return null;
            }

            var scanner = scope.ServiceProvider.GetRequiredService<IAwsResourceScanner>();
            var outcome = await ScanAsync(scanner, workspace.Id, settings, ct);
            var stored = _store.GetFindings(workspace.Id);
            var now = DateTime.UtcNow;
            var (opened, resolved) = Merge(stored, outcome.Findings, outcome.Ran, outcome.RanOk, now);

            if (settings.Target == AgentTargets.Aws && scanner is AwsResourceScanner aws)
                await AttributeAsync(aws, workspace.Id, opened, ct);

            var open = stored.Findings.Count(f => f.ResolvedAt is null);
            var status = outcome.Ran.Count == 0 ? "skipped" : outcome.RanOk.Count == outcome.Ran.Count ? "success" : outcome.RanOk.Count > 0 ? "partial" : "error";
            var summary = outcome.Ran.Count == 0
                ? "No checks are enabled."
                : $"{open} open finding(s): {opened.Count} new, {resolved.Count} resolved. Checked {string.Join(", ", outcome.Ran)} on {(settings.Target == AgentTargets.LocalStack ? "LocalStack" : "AWS")}" +
                  (outcome.Errors.Count > 0 ? ". Problems: " + string.Join(" | ", outcome.Errors) : ".");
            summary = AiContextRedactor.Scrub(summary);
            var check = new AgentWatchCheck(now, status, summary, open, opened.Count, resolved.Count);
            stored.History.Add(check);
            _store.SaveFindings(stored);

            // Re-read so a settings change made during the scan is kept.
            var latest = _store.GetWatch(workspaceId) ?? settings;
            latest.LastRunAt = now;
            latest.LastStatus = status;
            latest.LastSummary = summary;
            if (latest.OrganizationId is null) latest.OrganizationId = workspace.OrganizationId;
            if (_store.GetWatch(workspaceId) is not null) _store.SaveWatch(latest);

            var important = opened.Where(IsImportant).ToList();
            if (important.Count > 0)
            {
                await NotifyAsync(scope, workspace, important, ct);
                if (latest.AutoInvestigate && latest.Enabled && trigger == "schedule")
                {
                    var session = _runner.StartInvestigation(workspace, latest, important);
                    foreach (var f in important) f.InvestigationSessionId = session.Id;
                    _store.SaveFindings(stored);
                }
            }
            _logger.LogInformation("Watcher check of workspace {WorkspaceId} ({Trigger}): {Summary}", workspaceId, trigger, summary);
            return check;
        }
        finally
        {
            gate.Release();
        }
    }

    internal static bool IsImportant(AgentFinding f) =>
        f.Kind is "drift" or "missing" || AgentToolbox.SeverityRank(f.Severity) <= 1;

    internal sealed record ScanOutcome(List<AgentFinding> Findings, HashSet<string> Ran, HashSet<string> RanOk, List<string> Errors);

    /// <summary>Runs the enabled checks and turns their reports into findings with stable keys.</summary>
    internal static async Task<ScanOutcome> ScanAsync(IAwsResourceScanner scanner, Guid workspaceId, AgentWatchSettings settings, CancellationToken ct)
    {
        var findings = new List<AgentFinding>();
        var ran = new HashSet<string>();
        var ranOk = new HashSet<string>();
        var errors = new List<string>();
        var target = settings.Target;

        if (settings.CheckDrift)
        {
            ran.Add("drift");
            var drift = await scanner.CompareStateWithLiveAsync(workspaceId, target, ct);
            var scanErrors = drift.MissingFromAws.Where(m => m.StartsWith("Scan errors:")).ToList();
            if (drift.Status != "error") ranOk.Add("drift");
            if (drift.Status != "success" || scanErrors.Count > 0)
            {
                var detail = scanErrors.Count > 0 ? string.Join(" | ", scanErrors) : $"status {drift.Status}";
                errors.Add("drift: " + detail);
                findings.Add(new AgentFinding { Key = "scan_error:drift", Kind = "scan_error", Severity = "low", Resource = "drift check", Title = "The drift check could not fully run", Detail = detail });
            }
            foreach (var d in drift.DriftedResources)
                findings.Add(new AgentFinding
                {
                    Key = $"drift:{d.Address}",
                    Kind = "drift",
                    Severity = "high",
                    Resource = d.Address,
                    ResourceId = d.ResourceId,
                    Title = "Changed outside Terraform",
                    Detail = string.Join("; ", d.Drifts.Select(p => $"{p.Property}: expected {p.Expected}, actual {p.Actual}")),
                });
            foreach (var m in drift.MissingFromAws.Where(m => !m.StartsWith("Scan errors:")))
            {
                var (address, id) = SplitMissing(m);
                findings.Add(new AgentFinding
                {
                    Key = $"missing:{address}",
                    Kind = "missing",
                    Severity = "high",
                    Resource = address,
                    ResourceId = id,
                    Title = "In the state but not found in AWS (deleted outside Terraform?)",
                    Detail = id is null ? "" : $"id {id}",
                });
            }
            if (drift.OrphanedInAws.Count > 0)
                findings.Add(new AgentFinding
                {
                    Key = "unmanaged:summary",
                    Kind = "unmanaged",
                    Severity = "info",
                    Resource = "account",
                    Title = $"{drift.OrphanedInAws.Count} live resource(s) are not in this workspace's state",
                    Detail = "They may belong to other workspaces or be unmanaged: " +
                             string.Join(", ", drift.OrphanedInAws.Take(10).Select(o => $"{o.ResourceType} {o.ResourceId}")) +
                             (drift.OrphanedInAws.Count > 10 ? ", ..." : ""),
                });
        }

        if (settings.CheckSecurity)
        {
            ran.Add("security");
            var audit = await scanner.RunSecurityAuditAsync(workspaceId, target, ct);
            if (audit.Status != "error") ranOk.Add("security");
            foreach (var f in audit.Findings)
            {
                if (f.Category == "Scan")
                {
                    errors.Add("security: " + f.Issue);
                    findings.Add(new AgentFinding { Key = "scan_error:security", Kind = "scan_error", Severity = "low", Resource = "security audit", Title = "The security audit could not fully run", Detail = f.Issue });
                    continue;
                }
                findings.Add(new AgentFinding
                {
                    Key = $"security:{f.Category}:{f.Resource}:{f.Issue}",
                    Kind = "security",
                    Severity = f.Severity,
                    Resource = f.Resource,
                    ResourceId = f.Resource.StartsWith("s3://") ? f.Resource[5..] : f.Resource.Split(' ')[0],
                    Title = f.Issue,
                    Detail = f.Remediation + (f.CisControl is null ? "" : $" ({f.CisControl})"),
                });
            }
        }

        if (settings.CheckCost)
        {
            ran.Add("cost");
            var cost = await scanner.ScanCostOptimizationsAsync(workspaceId, target, ct);
            if (cost.Status != "error") ranOk.Add("cost");
            foreach (var f in cost.Findings)
            {
                if (f.ResourceType == "scan")
                {
                    errors.Add("cost: " + f.Issue);
                    findings.Add(new AgentFinding { Key = "scan_error:cost", Kind = "scan_error", Severity = "low", Resource = "cost scan", Title = "The cost scan could not fully run", Detail = f.Issue });
                    continue;
                }
                findings.Add(new AgentFinding
                {
                    Key = $"cost:{f.ResourceType}:{f.Resource}:{f.Issue}",
                    Kind = "cost",
                    Severity = "low",
                    Resource = $"{f.ResourceType} {f.Resource}",
                    ResourceId = f.Resource,
                    Title = f.Issue,
                    Detail = $"{f.Recommendation} (about ${f.CurrentMonthlyCost - f.OptimizedMonthlyCost:0.##}/month)",
                });
            }
        }

        // One finding per key (a scanner may report the same issue twice).
        var unique = findings.GroupBy(f => f.Key).Select(g => g.First()).ToList();
        foreach (var f in unique)
        {
            f.Title = AiContextRedactor.Scrub(f.Title);
            f.Detail = AiContextRedactor.Scrub(f.Detail);
        }
        return new ScanOutcome(unique, ran, ranOk, errors.Select(AiContextRedactor.Scrub).ToList());
    }

    private static (string Address, string? Id) SplitMissing(string entry)
    {
        var i = entry.IndexOf(" (id: ", StringComparison.Ordinal);
        if (i < 0) return (entry, null);
        var id = entry[(i + 6)..].TrimEnd(')');
        return (entry[..i], string.IsNullOrWhiteSpace(id) ? null : id);
    }

    internal static string CategoryOf(string key)
    {
        if (key.StartsWith("scan_error:")) return key.Split(':')[1];
        var prefix = key.Split(':')[0];
        return prefix is "drift" or "missing" or "unmanaged" ? "drift" : prefix;
    }

    /// <summary>
    /// Merges a scan into the stored findings: new keys are opened, known ones updated, resolved ones
    /// reopened, and open findings that a successful check no longer reports are resolved. Findings
    /// of a check that did not run, or failed entirely, are left as they are.
    /// </summary>
    internal static (List<AgentFinding> Opened, List<AgentFinding> Resolved) Merge(
        AgentWorkspaceFindings stored, IReadOnlyList<AgentFinding> scanned, IReadOnlySet<string> ran, IReadOnlySet<string> ranOk, DateTime now)
    {
        var opened = new List<AgentFinding>();
        var resolved = new List<AgentFinding>();
        var existing = stored.Findings.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.First());
        var seen = new HashSet<string>();

        foreach (var f in scanned)
        {
            seen.Add(f.Key);
            if (existing.TryGetValue(f.Key, out var known))
            {
                if (known.ResolvedAt is not null)
                {
                    known.ResolvedAt = null;
                    known.FirstSeen = now;
                    known.ChangedBy = null;
                    known.InvestigationSessionId = null;
                    opened.Add(known);
                }
                known.LastSeen = now;
                known.Severity = f.Severity;
                known.Title = f.Title;
                known.Detail = f.Detail;
                known.Resource = f.Resource;
                known.ResourceId = f.ResourceId;
                known.Kind = f.Kind;
            }
            else
            {
                f.FirstSeen = now;
                f.LastSeen = now;
                stored.Findings.Add(f);
                opened.Add(f);
            }
        }

        foreach (var f in stored.Findings.Where(f => f.ResolvedAt is null && !seen.Contains(f.Key)))
        {
            var category = CategoryOf(f.Key);
            var eligible = f.Kind == "scan_error" ? ran.Contains(category) : ranOk.Contains(category);
            if (!eligible) continue;
            f.ResolvedAt = now;
            resolved.Add(f);
        }
        return (opened, resolved);
    }

    /// <summary>Adds "changed by" from CloudTrail to new drift and missing-resource findings (best effort).</summary>
    private async Task AttributeAsync(AwsResourceScanner aws, Guid workspaceId, List<AgentFinding> opened, CancellationToken ct)
    {
        var candidates = opened.Where(f => f.Kind is "drift" or "missing" && !string.IsNullOrWhiteSpace(f.ResourceId)).Take(5).ToList();
        if (candidates.Count == 0) return;
        try
        {
            var sc = await aws.CreateContextAsync(workspaceId, AgentTargets.Aws, ct);
            if (sc is null) return;
            foreach (var f in candidates)
            {
                var (events, error) = await AgentToolbox.LookupTrailAsync(sc, f.ResourceId, 72, 5, ct);
                if (error is not null) break; // no CloudTrail access: do not try every finding
                var latest = events.FirstOrDefault();
                if (latest is not null) f.ChangedBy = AiContextRedactor.Scrub($"{latest.User} ({latest.EventName} at {latest.Time:u})");
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "CloudTrail attribution failed for workspace {WorkspaceId}", workspaceId);
        }
    }

    private async Task NotifyAsync(IServiceScope scope, WorkspaceEntity workspace, List<AgentFinding> findings, CancellationToken ct)
    {
        try
        {
            var notifications = scope.ServiceProvider.GetService<INotificationService>();
            if (notifications is null) return;
            var top = findings.OrderBy(f => AgentToolbox.SeverityRank(f.Severity)).Take(3)
                .Select(f => $"[{f.Severity}] {f.Resource}: {f.Title}" + (f.ChangedBy is null ? "" : $" (by {f.ChangedBy})"));
            await notifications.CreateNotificationsForEventAsync(new NotificationEvent(
                "agent.watch.finding",
                $"AWS watcher: {findings.Count} new finding(s) in {workspace.Name}",
                string.Join("\n", top) + (findings.Count > 3 ? $"\n...and {findings.Count - 3} more" : ""),
                "workspace", workspace.Id, workspace.Id, workspace.OrganizationId), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send watcher notifications for workspace {WorkspaceId}", workspace.Id);
        }
    }
}

/// <summary>Runs <see cref="AgentWatcher"/> for every workspace whose watch interval has passed.</summary>
public sealed class AgentWatcherService : BackgroundService
{
    private readonly AgentWatcher _watcher;
    private readonly AgentStore _store;
    private readonly AgentConfig _config;
    private readonly ILogger<AgentWatcherService> _logger;

    public AgentWatcherService(AgentWatcher watcher, AgentStore store, IOptions<AgentConfig> config, ILogger<AgentWatcherService> logger)
    {
        _watcher = watcher;
        _store = store;
        _config = config.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_config.Enabled)
            {
                foreach (var settings in _store.AllWatchSettings().Where(s => s.Enabled))
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    var interval = TimeSpan.FromMinutes(Math.Max(1, settings.IntervalMinutes));
                    if (settings.LastRunAt is { } last && DateTime.UtcNow - last < interval) continue;
                    try
                    {
                        await _watcher.RunCheckAsync(settings.WorkspaceId, "schedule", stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Watcher check failed for workspace {WorkspaceId}", settings.WorkspaceId);
                        settings.LastRunAt = DateTime.UtcNow;
                        settings.LastStatus = "error";
                        settings.LastSummary = AiContextRedactor.Scrub(ex.Message);
                        _store.SaveWatch(settings);
                    }
                }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _config.WatchLoopSeconds)), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}

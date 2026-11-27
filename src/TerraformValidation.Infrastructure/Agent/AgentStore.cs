using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;

namespace TerraformValidation.Infrastructure.Agent;

/// <summary>
/// File-based storage for agent sessions, watcher settings and findings (JSON files under
/// <see cref="AgentConfig.DataDirectory"/>). Sessions are cached in memory and written after every
/// change. Designed for a single API instance, which is how the platform is deployed.
/// </summary>
public sealed class AgentStore
{
    private const int MaxEvents = 3000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _root;
    private readonly ConcurrentDictionary<Guid, AgentSession> _sessions = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _sessionLocks = new();
    private readonly object _fileGate = new();
    private bool _sessionsLoaded;

    public AgentStore(IOptions<AgentConfig> config)
    {
        _root = string.IsNullOrWhiteSpace(config.Value.DataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "terraform-platform", "agent")
            : config.Value.DataDirectory!;
        Directory.CreateDirectory(Path.Combine(_root, "sessions"));
        Directory.CreateDirectory(Path.Combine(_root, "backups"));
        Directory.CreateDirectory(Path.Combine(_root, "watch"));
    }

    public string BackupDirectory(Guid sessionId)
    {
        var dir = Path.Combine(_root, "backups", sessionId.ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Serialises work on one session (one agent loop at a time).</summary>
    public SemaphoreSlim LockFor(Guid sessionId) => _sessionLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));

    // ---- sessions --------------------------------------------------------------------------

    private void EnsureSessionsLoaded()
    {
        if (_sessionsLoaded) return;
        lock (_fileGate)
        {
            if (_sessionsLoaded) return;
            foreach (var file in Directory.GetFiles(Path.Combine(_root, "sessions"), "*.json"))
            {
                try
                {
                    var session = JsonSerializer.Deserialize<AgentSession>(File.ReadAllText(file), Json);
                    if (session is null) continue;
                    // A loop that was running when the server stopped cannot continue.
                    if (session.Status == AgentSessionStatus.Running)
                    {
                        session.Status = AgentSessionStatus.Idle;
                        session.StatusMessage = "Interrupted by a server restart. Send a message to continue.";
                    }
                    _sessions[session.Id] = session;
                }
                catch { /* skip unreadable files */ }
            }
            _sessionsLoaded = true;
        }
    }

    public AgentSession? Get(Guid id)
    {
        EnsureSessionsLoaded();
        return _sessions.TryGetValue(id, out var s) ? s : null;
    }

    public List<AgentSessionSummary> List(Guid workspaceId, string? userId)
    {
        EnsureSessionsLoaded();
        return _sessions.Values
            .Where(s => s.WorkspaceId == workspaceId && (userId is null || s.UserId == userId || s.Source == "watcher"))
            .OrderByDescending(s => s.UpdatedAt)
            .Select(s => new AgentSessionSummary(s.Id, s.WorkspaceId, s.Title, s.Status, s.Mode, s.Target, s.CreatedAt, s.UpdatedAt,
                s.Changes.Count(c => !c.Reverted), s.Source))
            .ToList();
    }

    public void Save(AgentSession session)
    {
        EnsureSessionsLoaded();
        session.UpdatedAt = DateTime.UtcNow;
        if (session.Events.Count > MaxEvents)
            session.Events.RemoveRange(0, session.Events.Count - MaxEvents);
        _sessions[session.Id] = session;
        string json;
        lock (session) json = JsonSerializer.Serialize(session, Json);
        var path = Path.Combine(_root, "sessions", session.Id.ToString("N") + ".json");
        lock (_fileGate)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
    }

    public void Delete(Guid id)
    {
        _sessions.TryRemove(id, out _);
        lock (_fileGate)
        {
            try { File.Delete(Path.Combine(_root, "sessions", id.ToString("N") + ".json")); } catch { }
            try { Directory.Delete(Path.Combine(_root, "backups", id.ToString("N")), recursive: true); } catch { }
        }
    }

    public AgentEvent AddEvent(AgentSession session, AgentEvent evt)
    {
        lock (session)
        {
            evt.Seq = session.NextSeq++;
            evt.Timestamp = DateTime.UtcNow;
            session.Events.Add(evt);
        }
        return evt;
    }

    public List<AgentEvent> EventsAfter(AgentSession session, long afterSeq)
    {
        lock (session) return session.Events.Where(e => e.Seq > afterSeq).ToList();
    }

    // ---- watcher ---------------------------------------------------------------------------

    private string WatchFile => Path.Combine(_root, "watch", "settings.json");
    private string FindingsFile(Guid workspaceId) => Path.Combine(_root, "watch", $"findings-{workspaceId:N}.json");

    public List<AgentWatchSettings> AllWatchSettings()
    {
        lock (_fileGate)
        {
            if (!File.Exists(WatchFile)) return new();
            try { return JsonSerializer.Deserialize<List<AgentWatchSettings>>(File.ReadAllText(WatchFile), Json) ?? new(); }
            catch { return new(); }
        }
    }

    public AgentWatchSettings? GetWatch(Guid workspaceId) => AllWatchSettings().FirstOrDefault(w => w.WorkspaceId == workspaceId);

    public void SaveWatch(AgentWatchSettings settings)
    {
        lock (_fileGate)
        {
            var all = File.Exists(WatchFile)
                ? (JsonSerializer.Deserialize<List<AgentWatchSettings>>(File.ReadAllText(WatchFile), Json) ?? new())
                : new List<AgentWatchSettings>();
            all.RemoveAll(w => w.WorkspaceId == settings.WorkspaceId);
            all.Add(settings);
            File.WriteAllText(WatchFile, JsonSerializer.Serialize(all, Json));
        }
    }

    public AgentWorkspaceFindings GetFindings(Guid workspaceId)
    {
        lock (_fileGate)
        {
            var file = FindingsFile(workspaceId);
            if (!File.Exists(file)) return new AgentWorkspaceFindings { WorkspaceId = workspaceId };
            try { return JsonSerializer.Deserialize<AgentWorkspaceFindings>(File.ReadAllText(file), Json) ?? new() { WorkspaceId = workspaceId }; }
            catch { return new AgentWorkspaceFindings { WorkspaceId = workspaceId }; }
        }
    }

    public void SaveFindings(AgentWorkspaceFindings findings)
    {
        if (findings.History.Count > 100) findings.History.RemoveRange(0, findings.History.Count - 100);
        // Keep resolved findings for a week.
        findings.Findings.RemoveAll(f => f.ResolvedAt is { } r && r < DateTime.UtcNow.AddDays(-7));
        lock (_fileGate)
            File.WriteAllText(FindingsFile(findings.WorkspaceId), JsonSerializer.Serialize(findings, Json));
    }
}

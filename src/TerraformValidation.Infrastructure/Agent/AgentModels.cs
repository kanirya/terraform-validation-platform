namespace TerraformValidation.Infrastructure.Agent;

public static class AgentModes
{
    /// <summary>File changes run straight away (they are backed up and can be reverted).</summary>
    public const string Auto = "auto";
    /// <summary>Every change waits for approval.</summary>
    public const string Ask = "ask";

    public static string Normalize(string? mode) => mode?.Trim().ToLowerInvariant() == Ask ? Ask : Auto;
}

public static class AgentTargets
{
    public const string Aws = "aws";
    public const string LocalStack = "localstack";

    public static string Normalize(string? target) =>
        target?.Trim().ToLowerInvariant() == LocalStack ? LocalStack : Aws;
}

public static class AgentSessionStatus
{
    public const string Idle = "idle";
    public const string Running = "running";
    public const string WaitingApproval = "waiting_approval";
    public const string Failed = "failed";
}

/// <summary>One entry of the session timeline shown in the UI.</summary>
public sealed class AgentEvent
{
    public long Seq { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    /// <summary>user, assistant, tool_call, tool_result, approval_required, approval_resolved, change, change_reverted, status, error, done.</summary>
    public string Type { get; set; } = "";
    public string? Text { get; set; }
    public string? Tool { get; set; }
    public string? ToolCallId { get; set; }
    public string? Arguments { get; set; }
    public string? Result { get; set; }
    public bool IsError { get; set; }
    public string? Diff { get; set; }
    public string? ChangeId { get; set; }
    public string? ApprovalId { get; set; }
}

/// <summary>A tool call waiting for the user's decision.</summary>
public sealed class AgentApproval
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string ToolCallId { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Arguments { get; set; } = "{}";
    public string Summary { get; set; } = "";
    public string? Diff { get; set; }
    public string Risk { get; set; } = "files"; // "files" or "aws"
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A file changed by the agent, with what is needed to undo it.</summary>
public sealed class AgentFileChange
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "edit"; // edit, create, delete, format
    public string? BackupFile { get; set; }
    public string ContentHashAfter { get; set; } = "";
    public string Diff { get; set; } = "";
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public bool Reverted { get; set; }
}

public sealed class AgentSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid? OrganizationId { get; set; }
    public string UserId { get; set; } = "";
    public string Title { get; set; } = "New session";
    public string Mode { get; set; } = AgentModes.Auto;
    public string Target { get; set; } = AgentTargets.Aws;
    public bool CanChangeFiles { get; set; }
    public bool CanApply { get; set; }
    public string Status { get; set; } = AgentSessionStatus.Idle;
    public string? StatusMessage { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public long NextSeq { get; set; } = 1;
    public List<AgentLlmMessage> Transcript { get; set; } = new();
    public List<AgentEvent> Events { get; set; } = new();
    public AgentApproval? PendingApproval { get; set; }
    /// <summary>Tool calls of the current assistant turn that still need a result (after an approval).</summary>
    public List<AgentToolCall> QueuedToolCalls { get; set; } = new();
    public List<AgentFileChange> Changes { get; set; } = new();
    public string? Source { get; set; } // "user" or "watcher"
    /// <summary>The plan saved by the agent's last terraform_plan; terraform_apply applies exactly this plan.</summary>
    public AgentPlanInfo? LastPlan { get; set; }
    /// <summary>Platform notes (reverts, setting changes) delivered to the model with the next user message.</summary>
    public List<string> PendingNotes { get; set; } = new();
}

public sealed class AgentPlanInfo
{
    public string Target { get; set; } = AgentTargets.Aws;
    public string PlanFile { get; set; } = "";
    /// <summary>Hash of the workspace's Terraform files when the plan was made; a later edit makes the plan stale.</summary>
    public string ConfigHash { get; set; } = "";
    public string Summary { get; set; } = "";
    public int Creates { get; set; }
    public int Updates { get; set; }
    public int Destroys { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed record AgentSessionSummary(
    Guid Id, Guid WorkspaceId, string Title, string Status, string Mode, string Target,
    DateTime CreatedAt, DateTime UpdatedAt, int ChangeCount, string? Source);

/// <summary>Watcher settings for one workspace.</summary>
public sealed class AgentWatchSettings
{
    public Guid WorkspaceId { get; set; }
    public Guid? OrganizationId { get; set; }
    public bool Enabled { get; set; }
    public int IntervalMinutes { get; set; } = 15;
    public string Target { get; set; } = AgentTargets.Aws;
    public bool CheckDrift { get; set; } = true;
    public bool CheckSecurity { get; set; } = true;
    public bool CheckCost { get; set; }
    /// <summary>Start an agent session (ask mode) to investigate new high or critical findings.</summary>
    public bool AutoInvestigate { get; set; }
    public string? UpdatedBy { get; set; }
    /// <summary>Whether the user who saved these settings had apply permission (investigation sessions act for them, in ask mode).</summary>
    public bool OwnerCanApply { get; set; }
    public DateTime? LastRunAt { get; set; }
    public string? LastStatus { get; set; }
    public string? LastSummary { get; set; }
}

/// <summary>Something the watcher noticed in AWS.</summary>
public sealed class AgentFinding
{
    /// <summary>Stable key, so the same problem is recognised across checks.</summary>
    public string Key { get; set; } = "";
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Kind { get; set; } = ""; // drift, missing, unmanaged, security, cost, scan_error
    public string Severity { get; set; } = "medium"; // critical, high, medium, low, info
    public string Resource { get; set; } = "";
    /// <summary>The AWS id or name of the resource (used to look up who changed it in CloudTrail).</summary>
    public string? ResourceId { get; set; }
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? ChangedBy { get; set; }
    public DateTime FirstSeen { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }
    public Guid? InvestigationSessionId { get; set; }
}

public sealed class AgentWorkspaceFindings
{
    public Guid WorkspaceId { get; set; }
    public List<AgentFinding> Findings { get; set; } = new();
    public List<AgentWatchCheck> History { get; set; } = new();
}

public sealed record AgentWatchCheck(DateTime At, string Status, string Summary, int Open, int New, int Resolved);

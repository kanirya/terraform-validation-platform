using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Agent;

namespace TerraformValidation.UnitTests.Agent;

/// <summary>Watcher findings (open, update, resolve, reopen), the check itself, and the diff helper.</summary>
public class AgentWatcherTests
{
    private static AgentFinding F(string key, string kind = "drift", string severity = "high") =>
        new() { Key = key, Kind = kind, Severity = severity, Resource = key, Title = key };

    [Fact]
    public void Merge_OpensUpdatesResolvesAndReopens()
    {
        var stored = new AgentWorkspaceFindings();
        var t0 = DateTime.UtcNow;
        var ran = new HashSet<string> { "drift", "security" };

        var (opened, resolved) = AgentWatcher.Merge(stored, new[] { F("drift:a"), F("security:x:y:z", "security") }, ran, ran, t0);
        Assert.Equal(2, opened.Count);
        Assert.Empty(resolved);

        (opened, resolved) = AgentWatcher.Merge(stored, new[] { F("drift:a") }, ran, ran, t0.AddMinutes(1));
        Assert.Empty(opened);
        Assert.Equal("security:x:y:z", Assert.Single(resolved).Key);
        Assert.Equal(t0.AddMinutes(1), stored.Findings.Single(f => f.Key == "drift:a").LastSeen);

        (opened, _) = AgentWatcher.Merge(stored, new[] { F("drift:a"), F("security:x:y:z", "security") }, ran, ran, t0.AddMinutes(2));
        Assert.Equal("security:x:y:z", Assert.Single(opened).Key); // reopened
        Assert.Equal(2, stored.Findings.Count(f => f.ResolvedAt is null));
    }

    [Fact]
    public void Merge_KeepsFindingsOfChecksThatDidNotRunOrFailed()
    {
        var stored = new AgentWorkspaceFindings();
        var all = new HashSet<string> { "drift", "security", "cost" };
        AgentWatcher.Merge(stored, new[] { F("drift:a"), F("cost:t:r:i", "cost", "low") }, all, all, DateTime.UtcNow);

        // Cost did not run and the drift check failed entirely: nothing is resolved.
        var (_, resolved) = AgentWatcher.Merge(stored, Array.Empty<AgentFinding>(), new HashSet<string> { "drift" }, new HashSet<string>(), DateTime.UtcNow);
        Assert.Empty(resolved);
    }

    [Fact]
    public async Task Check_TurnsDriftAndAuditIntoFindings_AndResolvesThemLater()
    {
        using var h = new AgentHarness();
        h.Store.SaveWatch(new AgentWatchSettings { WorkspaceId = h.WorkspaceId, Enabled = true, Target = AgentTargets.LocalStack, CheckDrift = true, CheckSecurity = true });
        h.Scanner.Drift = new StateDriftReport("success", 2, 3, 0, 1, 1, 1,
            new() { new("aws_s3_bucket.logs", "aws_s3_bucket", "demo-logs", new() { new("versioning", "true", "false") }) },
            new() { "aws_dynamodb_table.locks (id: locks)" },
            new() { new("aws_s3_bucket", "stray-bucket", "stray-bucket", "Not in this workspace's state") });
        h.Scanner.Security = new SecurityAuditReport("success", "high",
            new() { new("high", "Public Access", "s3://demo-logs", "Bucket has public ACL grants", "Remove public grants", "CIS 2.1.5") },
            new(0, 1, 0, 0, 3));

        var check = await h.Watcher.RunCheckAsync(h.WorkspaceId, "manual", CancellationToken.None);

        Assert.NotNull(check);
        Assert.Equal("success", check!.Status);
        Assert.Equal(4, check.New);
        var findings = h.Store.GetFindings(h.WorkspaceId).Findings;
        var drift = findings.Single(f => f.Kind == "drift");
        Assert.Equal("demo-logs", drift.ResourceId);
        Assert.Contains("versioning: expected true, actual false", drift.Detail);
        Assert.Equal("locks", findings.Single(f => f.Kind == "missing").ResourceId);
        Assert.Contains(findings, f => f.Kind == "unmanaged" && f.Severity == "info");
        Assert.Contains(findings, f => f.Kind == "security" && f.ResourceId == "demo-logs");
        Assert.NotNull(h.Store.GetWatch(h.WorkspaceId)!.LastRunAt);

        // The problems are fixed: the next check resolves them.
        h.Scanner.Drift = new StateDriftReport("success", 2, 2, 2, 0, 0, 0, new(), new(), new());
        h.Scanner.Security = new SecurityAuditReport("success", "low", new(), new(0, 0, 0, 0, 4));
        check = await h.Watcher.RunCheckAsync(h.WorkspaceId, "manual", CancellationToken.None);
        Assert.Equal(4, check!.Resolved);
        Assert.Equal(0, check.Open);
    }

    [Fact]
    public async Task Check_WithAutoInvestigate_StartsAnAskModeSession()
    {
        using var h = new AgentHarness();
        h.Store.SaveWatch(new AgentWatchSettings { WorkspaceId = h.WorkspaceId, Enabled = true, Target = AgentTargets.LocalStack, CheckSecurity = false, AutoInvestigate = true, UpdatedBy = "user-1", OwnerCanApply = true });
        h.Scanner.Drift = new StateDriftReport("success", 1, 1, 0, 1, 0, 0,
            new() { new("aws_s3_bucket.logs", "aws_s3_bucket", "demo-logs", new() { new("versioning", "true", "false") }) }, new(), new());
        h.Llm.ThenText("I looked into it.");

        await h.Watcher.RunCheckAsync(h.WorkspaceId, "schedule", CancellationToken.None);

        var summary = Assert.Single(h.Store.List(h.WorkspaceId, null));
        var session = h.Store.Get(summary.Id)!;
        await h.WaitAsync(session);
        Assert.Equal("watcher", session.Source);
        Assert.Equal(AgentModes.Ask, session.Mode);
        Assert.Contains("aws_s3_bucket.logs", session.Transcript.First().Text);
        Assert.Equal(session.Id, h.Store.GetFindings(h.WorkspaceId).Findings.Single().InvestigationSessionId);
    }

    [Fact]
    public void Diff_ShowsOnlyChangedLinesWithContext()
    {
        var before = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line {i}")) + "\n";
        var after = before.Replace("line 10\n", "line ten\n");
        var (diff, stats) = AgentDiff.Unified(before, after, "main.tf");
        Assert.Equal(new AgentDiff.Stats(1, 1), stats);
        Assert.Contains("-line 10", diff);
        Assert.Contains("+line ten", diff);
        Assert.Contains("@@ -7,7 +7,7 @@", diff);
        Assert.DoesNotContain("line 2\n", diff);

        var (created, createdStats) = AgentDiff.Unified(null, "a\nb\n", "new.tf");
        Assert.StartsWith("--- /dev/null", created);
        Assert.Equal(2, createdStats.Added);
    }

    [Theory]
    [InlineData("aws_s3_bucket.logs", "my-bucket", true)]
    [InlineData("module.net.aws_vpc.main", "vpc-123", true)]
    [InlineData("aws_instance.web[0]", "i-1", true)]
    [InlineData("-state=/tmp/x", "id", false)]
    [InlineData("aws_s3_bucket.logs", "-lock=false", false)]
    [InlineData("aws_s3_bucket.logs; rm -rf /", "id", false)]
    public void ImportArguments_AreValidated(string address, string id, bool valid) =>
        Assert.Equal(valid, AgentToolbox.ValidateImportArgs(address, id) is null);
}

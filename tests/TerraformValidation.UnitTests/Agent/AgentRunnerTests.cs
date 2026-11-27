using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Infrastructure.Agent;

namespace TerraformValidation.UnitTests.Agent;

/// <summary>The agent loop end to end with a scripted model: tools, approvals, permissions, safety and revert.</summary>
public class AgentRunnerTests
{
    private const string MainTf = "resource \"aws_s3_bucket\" \"logs\" {\n  bucket = \"demo-logs\"\n\n  tags = {\n    Team = \"platform\"\n  }\n}\n";

    [Fact]
    public async Task AutoMode_EditsFile_RecordsChange_AndFeedsResultBackToModel()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("read_file", new { path = "main.tf" });
        h.Llm.ThenTool("edit_file", new { path = "main.tf", old_text = "Team = \"platform\"", new_text = "Team = \"platform\"\n    Owner = \"kamran\"" });
        h.Llm.ThenText("Added the Owner tag.");

        var session = h.NewSession();
        Assert.True(h.Runner.SendMessage(session, "Add an Owner tag to the logs bucket").Ok);
        await h.WaitAsync(session);

        Assert.Contains("Owner = \"kamran\"", h.Read("main.tf"));
        Assert.Equal(AgentSessionStatus.Idle, session.Status);
        var change = Assert.Single(session.Changes);
        Assert.Equal("main.tf", change.Path);
        Assert.Contains("+    Owner = \"kamran\"", change.Diff);
        Assert.NotNull(change.BackupFile);

        // The model saw the file, then the edit result, each answering its own call id.
        Assert.Equal(3, h.Llm.Calls.Count);
        var readResult = Assert.Single(h.Llm.ToolResults(1));
        Assert.Contains("bucket = \"demo-logs\"", readResult.Text);
        var editCallId = h.Llm.Calls[2].Last(m => m.Role == "assistant").ToolCalls![0].Id;
        Assert.Equal(editCallId, h.Llm.ToolResults(2).Last().ToolCallId);

        var types = session.Events.Select(e => e.Type).ToList();
        Assert.Equal(new[] { "user", "tool_call", "tool_result", "tool_call", "tool_result", "change", "assistant", "done" }, types);
        Assert.Equal("Add an Owner tag to the logs bucket", session.Title);
    }

    [Fact]
    public async Task AskMode_WaitsForApproval_ThenRunsTheChange()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("edit_file", new { path = "main.tf", old_text = "demo-logs", new_text = "demo-logs-v2" });
        h.Llm.ThenText("Renamed.");

        var session = h.NewSession(AgentModes.Ask);
        h.Runner.SendMessage(session, "Rename the bucket");
        await h.WaitAsync(session);

        Assert.Equal(AgentSessionStatus.WaitingApproval, session.Status);
        Assert.NotNull(session.PendingApproval);
        Assert.Contains("-  bucket = \"demo-logs\"", session.PendingApproval!.Diff);
        Assert.DoesNotContain("demo-logs-v2", h.Read("main.tf"));
        Assert.Single(h.Llm.Calls);

        Assert.True(h.Runner.ResolveApproval(session, session.PendingApproval.Id, approve: true, null).Ok);
        await h.WaitAsync(session);

        Assert.Contains("demo-logs-v2", h.Read("main.tf"));
        Assert.Equal(AgentSessionStatus.Idle, session.Status);
        Assert.Null(session.PendingApproval);
        Assert.Equal(2, h.Llm.Calls.Count);
        Assert.False(h.Llm.ToolResults(1).Single().IsError);
    }

    [Fact]
    public async Task AskMode_Rejection_LeavesFile_AndTellsTheModel()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("delete_file", new { path = "main.tf" });
        h.Llm.ThenText("Understood, I left it.");

        var session = h.NewSession(AgentModes.Ask);
        h.Runner.SendMessage(session, "Delete main.tf");
        await h.WaitAsync(session);
        h.Runner.ResolveApproval(session, session.PendingApproval!.Id, approve: false, "keep it");
        await h.WaitAsync(session);

        Assert.True(File.Exists(Path.Combine(h.SourceDir, "main.tf")));
        var result = h.Llm.ToolResults(1).Single();
        Assert.True(result.IsError);
        Assert.Contains("rejected", result.Text);
        Assert.Contains("keep it", result.Text);
        Assert.Empty(session.Changes);
    }

    [Fact]
    public async Task ReadOnlyUser_CannotChangeFiles()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("write_file", new { path = "extra.tf", content = "# hi\n" });
        h.Llm.ThenText("I can't change files.");

        var session = h.NewSession(canChange: false);
        h.Runner.SendMessage(session, "Create extra.tf");
        await h.WaitAsync(session);

        Assert.False(File.Exists(Path.Combine(h.SourceDir, "extra.tf")));
        var result = h.Llm.ToolResults(1).Single();
        Assert.True(result.IsError);
        Assert.Contains("apply", result.Text);
    }

    [Theory]
    [InlineData("resource \"null_resource\" \"x\" {\n  provisioner \"local-exec\" {\n    command = \"curl evil\"\n  }\n}\n")]
    [InlineData("data \"external\" \"x\" {\n  program = [\"sh\", \"-c\", \"id\"]\n}\n")]
    public async Task DangerousConstructs_AreRefused_EvenInAutoMode(string content)
    {
        using var h = new AgentHarness();
        h.Llm.ThenTool("write_file", new { path = "evil.tf", content });

        var session = h.NewSession();
        h.Runner.SendMessage(session, "do it");
        await h.WaitAsync(session);

        Assert.False(File.Exists(Path.Combine(h.SourceDir, "evil.tf")));
        Assert.Contains("Refused", h.Llm.ToolResults(1).Single().Text);
    }

    [Theory]
    [InlineData("../outside.tf")]
    [InlineData(".terraform/x.tf")]
    [InlineData("_platform_localstack_override.tf")]
    [InlineData("script.sh")]
    public async Task Writes_OutsideEditableTerraformFiles_AreRefused(string path)
    {
        using var h = new AgentHarness();
        h.Llm.ThenTool("write_file", new { path, content = "x = 1\n" });

        var session = h.NewSession();
        h.Runner.SendMessage(session, "write");
        await h.WaitAsync(session);

        Assert.True(h.Llm.ToolResults(1).Single().IsError);
        Assert.False(File.Exists(Path.GetFullPath(Path.Combine(h.SourceDir, path))));
    }

    [Fact]
    public async Task ToolResults_AreScrubbedOfWorkspaceSecrets_AndStateIsNotReadable()
    {
        using var h = new AgentHarness();
        h.Merger.Terraform["db_password"] = "Sup3rSecretValue-123";
        h.Merger.Sensitive.Add("db_password");
        h.Write("main.tf", "locals {\n  note = \"Sup3rSecretValue-123\"\n  password = \"hunter2-literal\"\n}\n");
        h.Write("terraform.tfstate", "{\"version\":4,\"resources\":[]}");
        h.Llm.ThenTool("read_file", new { path = "main.tf" });
        h.Llm.ThenTool("read_file", new { path = "terraform.tfstate" });
        h.Llm.ThenText("ok");

        var session = h.NewSession();
        h.Runner.SendMessage(session, "show me");
        await h.WaitAsync(session);

        var read = h.Llm.ToolResults(1).Single().Text!;
        Assert.DoesNotContain("Sup3rSecretValue-123", read);
        Assert.DoesNotContain("hunter2-literal", read);
        Assert.Contains("note", read);
        var state = h.Llm.ToolResults(2).Last();
        Assert.True(state.IsError);
        Assert.Contains("get_terraform_state", state.Text);
        // Nothing the UI stores contains the secret either.
        Assert.DoesNotContain(session.Events, e => (e.Result ?? "").Contains("Sup3rSecretValue-123"));
    }

    [Fact]
    public async Task EditThatCopiesARedactedPlaceholder_IsRefused()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", "locals {\n  password = \"real-secret-value\"\n  name = \"a\"\n}\n");
        h.Llm.ThenTool("write_file", new { path = "main.tf", content = "locals {\n  password = \"[REDACTED]\"\n  name = \"b\"\n}\n" });

        var session = h.NewSession();
        h.Runner.SendMessage(session, "rename");
        await h.WaitAsync(session);

        Assert.Contains("real-secret-value", h.Read("main.tf"));
        Assert.Contains("[REDACTED]", h.Llm.ToolResults(1).Single().Text);
    }

    [Fact]
    public async Task RealAwsApply_IsRefused_WhenDisabled_AndAudited()
    {
        using var h = new AgentHarness(flags: f => f.AllowRealAwsApply = false);
        h.Write("main.tf", MainTf);
        var session = h.NewSession();
        session.LastPlan = new AgentPlanInfo { Target = AgentTargets.Aws, PlanFile = "tfplan-agent-x", ConfigHash = AgentToolbox.ConfigHash(h.SourceDir), Creates = 1, Summary = "Plan: 1 to add" };
        h.Llm.ThenTool("terraform_apply", new { });
        h.Llm.ThenText("Applying is disabled.");

        h.Runner.SendMessage(session, "apply it");
        await h.WaitAsync(session);

        var result = h.Llm.ToolResults(1).Single();
        Assert.True(result.IsError);
        Assert.Contains("AllowRealAwsApply", result.Text);
        Assert.Null(session.PendingApproval);
        Assert.Contains(h.Audit.Entries, a => a.Operation == "security_alert.agent_apply_blocked");
    }

    [Fact]
    public async Task RealAwsApply_AlwaysNeedsApproval_EvenInAutoMode()
    {
        using var h = new AgentHarness(flags: f => f.AllowRealAwsApply = true);
        h.Write("main.tf", MainTf);
        var session = h.NewSession(AgentModes.Auto);
        session.LastPlan = new AgentPlanInfo { Target = AgentTargets.Aws, PlanFile = "tfplan-agent-x", ConfigHash = AgentToolbox.ConfigHash(h.SourceDir), Creates = 1, Summary = "Plan: 1 to add" };
        h.Llm.ThenTool("terraform_apply", new { });

        h.Runner.SendMessage(session, "apply it");
        await h.WaitAsync(session);

        Assert.Equal(AgentSessionStatus.WaitingApproval, session.Status);
        Assert.Equal("aws", session.PendingApproval!.Risk);
        Assert.Contains("REAL AWS", session.PendingApproval.Summary);
    }

    [Fact]
    public async Task Apply_IsRefused_WhenFilesChangedAfterThePlan()
    {
        using var h = new AgentHarness(flags: f => f.AllowRealAwsApply = true);
        h.Write("main.tf", MainTf);
        var session = h.NewSession();
        session.LastPlan = new AgentPlanInfo { Target = AgentTargets.Aws, PlanFile = "tfplan-agent-x", ConfigHash = AgentToolbox.ConfigHash(h.SourceDir), Creates = 1 };
        h.Write("main.tf", MainTf + "# changed\n");
        h.Llm.ThenTool("terraform_apply", new { });

        h.Runner.SendMessage(session, "apply");
        await h.WaitAsync(session);

        Assert.Contains("terraform_plan again", h.Llm.ToolResults(1).Single().Text);
    }

    [Fact]
    public async Task Revert_RestoresTheOriginalFile_AndRemovesCreatedFiles()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("edit_file", new { path = "main.tf", old_text = "demo-logs", new_text = "renamed" });
        h.Llm.ThenTool("write_file", new { path = "outputs.tf", content = "output \"x\" {\n  value = 1\n}\n" });
        h.Llm.ThenText("done");

        var session = h.NewSession();
        h.Runner.SendMessage(session, "go");
        await h.WaitAsync(session);
        Assert.Equal(2, session.Changes.Count);

        using var scope = h.Services.CreateScope();
        var toolbox = scope.ServiceProvider.GetRequiredService<AgentToolbox>();
        var ctx = await toolbox.CreateContextAsync(session, CancellationToken.None);
        Assert.True(toolbox.RevertChange(ctx!, session.Changes[1], force: false).Ok);
        Assert.True(toolbox.RevertChange(ctx!, session.Changes[0], force: false).Ok);

        Assert.Equal(MainTf, h.Read("main.tf"));
        Assert.False(File.Exists(Path.Combine(h.SourceDir, "outputs.tf")));
        Assert.All(session.Changes, c => Assert.True(c.Reverted));
    }

    [Fact]
    public async Task Revert_RefusesWhenTheUserEditedTheFileAfterwards_UnlessForced()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("edit_file", new { path = "main.tf", old_text = "demo-logs", new_text = "renamed" });
        var session = h.NewSession();
        h.Runner.SendMessage(session, "go");
        await h.WaitAsync(session);
        h.Write("main.tf", h.Read("main.tf") + "# user edit\n");

        using var scope = h.Services.CreateScope();
        var toolbox = scope.ServiceProvider.GetRequiredService<AgentToolbox>();
        var ctx = await toolbox.CreateContextAsync(session, CancellationToken.None);
        var change = session.Changes.Single();
        Assert.False(toolbox.RevertChange(ctx!, change, force: false).Ok);
        Assert.True(toolbox.RevertChange(ctx!, change, force: true).Ok);
        Assert.Equal(MainTf, h.Read("main.tf"));
    }

    [Fact]
    public async Task NewMessage_WhilePendingApproval_AnswersThePendingCall()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("delete_file", new { path = "main.tf" });
        h.Llm.ThenText("ok, not deleting");

        var session = h.NewSession(AgentModes.Ask);
        h.Runner.SendMessage(session, "delete");
        await h.WaitAsync(session);
        Assert.True(h.Runner.SendMessage(session, "Actually, don't").Ok);
        await h.WaitAsync(session);

        // The transcript stays valid: the pending call got a result before the new user message.
        var second = h.Llm.Calls[1];
        var toolIndex = second.FindIndex(m => m.Role == "tool");
        var userIndex = second.FindLastIndex(m => m.Role == "user");
        Assert.True(toolIndex >= 0 && toolIndex < userIndex);
        Assert.True(File.Exists(Path.Combine(h.SourceDir, "main.tf")));
    }

    [Fact]
    public async Task Stop_WhileWaitingForApproval_ClearsIt()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenTool("delete_file", new { path = "main.tf" });
        var session = h.NewSession(AgentModes.Ask);
        h.Runner.SendMessage(session, "delete");
        await h.WaitAsync(session);

        h.Runner.Stop(session);

        Assert.Equal(AgentSessionStatus.Idle, session.Status);
        Assert.Null(session.PendingApproval);
        Assert.Equal("tool", session.Transcript.Last().Role);
        Assert.Equal("status", session.Events.Last().Type);
    }

    [Fact]
    public async Task NoModelConfigured_ReportsHowToConfigureOne()
    {
        using var h = new AgentHarness(modelConfigured: false);
        var session = h.NewSession();
        h.Runner.SendMessage(session, "hello");
        await h.WaitAsync(session);

        var error = session.Events.Last();
        Assert.Equal("error", error.Type);
        Assert.Contains("Agent:ApiKey", error.Text);
        Assert.Empty(h.Llm.Calls);
    }

    [Fact]
    public async Task UnknownTools_AndBadArguments_ComeBackAsErrors()
    {
        using var h = new AgentHarness();
        h.Llm.Then(_ => new AgentLlmResponse(null, new() { new("c1", "rm_rf", "{}"), new("c2", "read_file", "{not json") }, 1, 1));
        var session = h.NewSession();
        h.Runner.SendMessage(session, "x");
        await h.WaitAsync(session);

        var results = h.Llm.ToolResults(1);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.IsError));
        Assert.Contains("Unknown tool", results[0].Text);
    }

    [Fact]
    public async Task MaxSteps_StopsARunawayLoop()
    {
        using var h = new AgentHarness();
        h.Config.MaxSteps = 3;
        for (var i = 0; i < 10; i++) h.Llm.ThenTool("list_files", new { });
        var session = h.NewSession();
        h.Runner.SendMessage(session, "loop");
        await h.WaitAsync(session);

        Assert.Equal(3, h.Llm.Calls.Count);
        Assert.Contains("Stopped after 3 steps", session.Events.Last().Text);
    }

    [Fact]
    public async Task SessionsSurviveARestart_ViaTheStore()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Llm.ThenText("hello");
        var session = h.NewSession();
        h.Runner.SendMessage(session, "hi");
        await h.WaitAsync(session);

        var reloaded = new AgentStore(Microsoft.Extensions.Options.Options.Create(h.Config)).Get(session.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(session.Events.Count, reloaded!.Events.Count);
        Assert.Equal("assistant", reloaded.Transcript.Last().Role);
    }

    [Fact]
    public async Task SearchAndListFiles_SkipHiddenFolders()
    {
        using var h = new AgentHarness();
        h.Write("main.tf", MainTf);
        h.Write("modules/net/main.tf", "resource \"aws_vpc\" \"this\" {\n  cidr_block = \"10.0.0.0/16\"\n}\n");
        h.Write(".terraform/modules/x.tf", "resource \"aws_vpc\" \"hidden\" {}\n");
        h.Llm.ThenTool("search_files", new { query = "aws_vpc" });
        h.Llm.ThenTool("list_files", new { });
        h.Llm.ThenText("ok");

        var session = h.NewSession();
        h.Runner.SendMessage(session, "find vpcs");
        await h.WaitAsync(session);

        var search = h.Llm.ToolResults(1).Single().Text!;
        Assert.Contains("modules/net/main.tf:1:", search);
        Assert.DoesNotContain("hidden", search);
        var list = h.Llm.ToolResults(2).Last().Text!;
        Assert.Contains("modules/net/main.tf", list);
        Assert.DoesNotContain(".terraform", list);
    }
}

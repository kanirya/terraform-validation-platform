using System.Diagnostics;
using TerraformValidation.Infrastructure.Agent;

namespace TerraformValidation.UnitTests.Agent;

/// <summary>
/// The agent driving the real terraform binary (when it is installed). The configuration uses the
/// built-in terraform_data resource, so no provider has to be downloaded.
/// </summary>
public class AgentTerraformTests
{
    private const string Config = "resource \"terraform_data\" \"demo\" {\n  input = \"hello\"\n}\n\noutput \"value\" {\n  value = terraform_data.demo.output\n}\n";

    private static bool TerraformInstalled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("terraform", "version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            p!.WaitForExit(20_000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    [Fact]
    public async Task ValidatePlanApply_OnLocalStackTarget_InAutoMode()
    {
        if (!TerraformInstalled()) return;
        using var h = new AgentHarness();
        h.Write("main.tf", Config);
        h.Llm.ThenTool("terraform_validate", new { });
        h.Llm.ThenTool("terraform_plan", new { });
        h.Llm.ThenTool("terraform_apply", new { });
        h.Llm.ThenTool("get_terraform_state", new { });
        h.Llm.ThenText("Applied.");

        var session = h.NewSession(AgentModes.Auto, AgentTargets.LocalStack);
        h.Runner.SendMessage(session, "deploy it to localstack");
        await h.WaitAsync(session);

        Assert.Contains("is valid", h.Llm.ToolResults(1).Single().Text);
        var plan = h.Llm.ToolResults(2).Last();
        Assert.False(plan.IsError, plan.Text);
        Assert.Contains("1 to add", plan.Text);
        var apply = h.Llm.ToolResults(3).Last();
        Assert.False(apply.IsError, apply.Text);
        Assert.Contains("Apply complete", apply.Text);
        Assert.Contains("terraform_data.demo", h.Llm.ToolResults(4).Last().Text);
        Assert.Null(session.LastPlan);
        // LocalStack state stays in the platform's working copy, never in the user's folder.
        Assert.False(File.Exists(Path.Combine(h.SourceDir, "terraform.tfstate")));
    }

    [Fact]
    public async Task RealAwsApply_RunsOnlyAfterApproval_AndSyncsStateBack()
    {
        if (!TerraformInstalled()) return;
        using var h = new AgentHarness(flags: f =>
        {
            f.AllowRealAwsApply = true;
            f.EnableWorkspaceLocking = false; // the in-memory database cannot run the lock update
        });
        h.Write("main.tf", Config);
        h.Llm.ThenTool("terraform_plan", new { });
        h.Llm.ThenTool("terraform_apply", new { });
        h.Llm.ThenText("Done.");

        var session = h.NewSession(AgentModes.Auto, AgentTargets.Aws);
        h.Runner.SendMessage(session, "apply");
        await h.WaitAsync(session);

        Assert.Equal(AgentSessionStatus.WaitingApproval, session.Status);
        Assert.Contains("1 to add", session.PendingApproval!.Summary);
        Assert.False(File.Exists(Path.Combine(h.SourceDir, "terraform.tfstate")));

        h.Runner.ResolveApproval(session, session.PendingApproval.Id, approve: true, null);
        await h.WaitAsync(session);

        var apply = h.Llm.ToolResults(2).Last();
        Assert.False(apply.IsError, apply.Text);
        Assert.True(File.Exists(Path.Combine(h.SourceDir, "terraform.tfstate")));
        Assert.Contains(h.Audit.Entries, a => a.Operation == "agent.apply.completed" && a.Outcome == "success");
    }

    [Fact]
    public async Task Validate_ReportsErrorsWithFileAndLine()
    {
        if (!TerraformInstalled()) return;
        using var h = new AgentHarness();
        h.Write("main.tf", "resource \"terraform_data\" \"demo\" {\n  input = var.missing\n}\n");
        h.Llm.ThenTool("terraform_validate", new { });

        var session = h.NewSession(AgentModes.Auto, AgentTargets.LocalStack);
        h.Runner.SendMessage(session, "validate");
        await h.WaitAsync(session);

        var result = h.Llm.ToolResults(1).Single();
        Assert.True(result.IsError);
        Assert.Contains("NOT valid", result.Text);
        Assert.Contains("main.tf:2", result.Text);
    }

    [Fact]
    public async Task Fmt_FormatsFiles_AsRevertableChanges()
    {
        if (!TerraformInstalled()) return;
        using var h = new AgentHarness();
        const string messy = "resource \"terraform_data\" \"demo\" {\ninput=\"hello\"\n}\n";
        h.Write("main.tf", messy);
        h.Llm.ThenTool("terraform_fmt", new { });

        var session = h.NewSession(AgentModes.Auto, AgentTargets.LocalStack);
        h.Runner.SendMessage(session, "fmt");
        await h.WaitAsync(session);

        Assert.Contains("input = \"hello\"", h.Read("main.tf"));
        var change = Assert.Single(session.Changes);
        Assert.Equal("format", change.Kind);
        Assert.Equal(messy, File.ReadAllText(change.BackupFile!));
    }
}

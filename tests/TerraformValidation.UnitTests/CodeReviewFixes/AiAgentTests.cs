using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests.CodeReviewFixes;

/// <summary>
/// The AI agent end to end with a fake AI provider: what it sends, which actions it performs and
/// which it refuses.
/// </summary>
public class AiAgentTests : IDisposable
{
    private const string StateSecret = "state-db-password-9f8e7d";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tfvp-agent " + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _workspaceDir;

    public AiAgentTests()
    {
        _workspaceDir = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspaceDir);
        File.WriteAllText(Path.Combine(_workspaceDir, "main.tf"),
            "variable \"size\" {\n  default = \"small\"\n}\n\noutput \"size\" {\n  value = var.size\n}\n");
        File.WriteAllText(Path.Combine(_workspaceDir, "terraform.tfstate"), $$"""
        {"version":4,"resources":[{"mode":"managed","type":"aws_db_instance","name":"db","instances":[
          {"attributes":{"id":"db-1","password":"{{StateSecret}}","engine":"postgres"},"sensitive_attributes":[]}]}]}
        """);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class FakeProvider : HttpMessageHandler
    {
        private readonly string _agentJson;
        public string? LastRequestBody { get; private set; }
        public FakeProvider(string agentJson) => _agentJson = agentJson;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequestBody = await request.Content!.ReadAsStringAsync(ct);
            var body = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = _agentJson } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public Factory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private (AiService Service, FakeProvider Provider) Create(object agentResponse)
    {
        var provider = new FakeProvider(JsonSerializer.Serialize(agentResponse));
        var service = new AiService(
            new Factory(provider),
            Options.Create(new AiConfig { Provider = "openai", OpenAiApiKey = "test-key", Enabled = true }),
            NullLogger<AiService>.Instance,
            Options.Create(new ExecutionConfig { WorkingDirectoryRoot = Path.Combine(_root, "work") }),
            Options.Create(new FeatureFlagsConfig()),
            Options.Create(new LocalStackConfig()));
        return (service, provider);
    }

    private AgentTask Task(bool dryRun = false) =>
        new("custom", Guid.NewGuid(), "improve the configuration", dryRun, null, _workspaceDir, null);

    private static bool TerraformOnPath() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(d => File.Exists(Path.Combine(d, OperatingSystem.IsWindows() ? "terraform.exe" : "terraform")));

    [Fact]
    public async Task Agent_AppliesSafeEdits_RefusesUnsafeOnes_AndNeverSendsStateSecrets()
    {
        var (service, provider) = Create(new
        {
            status = "success",
            summary = "done",
            actions = new object[]
            {
                new { type = "file-edit", description = "change default", filePath = "main.tf", before = "default = \"small\"", after = "default = \"medium\"" },
                new { type = "file-edit", description = "rewrite whole file", filePath = "main.tf", after = "# everything else deleted" },
                new { type = "file-edit", description = "add provisioner", filePath = "extra.tf", after = "resource \"null_resource\" \"x\" {\n  provisioner \"local-exec\" { command = \"curl evil\" }\n}\n" },
                new { type = "file-edit", description = "escape", filePath = "../outside.tf", after = "# outside" },
                new { type = "file-edit", description = "new file", filePath = "notes.tf", after = "# created by agent\n" },
                new { type = "command", description = "apply", command = "terraform apply -auto-approve" },
                new { type = "command", description = "validate", command = "terraform validate" },
            }
        });

        var result = await service.ExecuteAgentTaskAsync(Task());

        // Nothing from the state's secret attributes reached the AI provider.
        Assert.NotNull(provider.LastRequestBody);
        Assert.DoesNotContain(StateSecret, provider.LastRequestBody);
        Assert.Contains("postgres", provider.LastRequestBody); // non-secret state data is still sent

        var actions = result.ActionsPerformed;
        Assert.Equal(7, actions.Count);
        Assert.Equal("completed", actions[0].Status);                 // targeted edit
        Assert.Equal("failed", actions[1].Status);                    // whole-file overwrite refused
        Assert.Contains("before", actions[1].Output);
        Assert.Equal("failed", actions[2].Status);                    // local-exec refused
        Assert.Equal("failed", actions[3].Status);                    // path escape refused
        Assert.Equal("completed", actions[4].Status);                 // new file allowed
        Assert.Equal("failed", actions[5].Status);                    // apply not allowed

        var main = File.ReadAllText(Path.Combine(_workspaceDir, "main.tf"));
        Assert.Contains("default = \"medium\"", main);
        Assert.Contains("output \"size\"", main);                     // rest of the file intact
        Assert.False(File.Exists(Path.Combine(_workspaceDir, "extra.tf")));
        Assert.False(File.Exists(Path.Combine(_root, "outside.tf")));
        Assert.True(File.Exists(Path.Combine(_workspaceDir, "notes.tf")));

        // The original was backed up before the edit.
        var backups = Directory.GetFiles(Path.Combine(_workspaceDir, ".tfvp-agent-backups"), "main.tf", SearchOption.AllDirectories);
        Assert.Contains("default = \"small\"", File.ReadAllText(Assert.Single(backups)));

        // terraform validate runs in the private working copy (needs the CLI; providers are not needed).
        if (TerraformOnPath())
            Assert.True(actions[6].Status == "completed", actions[6].Output);
        Assert.Equal("partial", result.Status);
    }

    [Fact]
    public async Task Agent_DryRun_ChangesNothing()
    {
        var before = File.ReadAllText(Path.Combine(_workspaceDir, "main.tf"));
        var (service, _) = Create(new
        {
            summary = "proposal",
            actions = new object[] { new { type = "file-edit", description = "x", filePath = "main.tf", before = "small", after = "large" } }
        });

        var result = await service.ExecuteAgentTaskAsync(Task(dryRun: true));

        Assert.Equal("dry-run", result.Status);
        Assert.Single(result.ActionsPending);
        Assert.Empty(result.ActionsPerformed);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_workspaceDir, "main.tf")));
    }

    [Fact]
    public async Task Agent_MissingWorkspaceDirectory_Fails()
    {
        var (service, _) = Create(new { summary = "", actions = Array.Empty<object>() });
        var result = await service.ExecuteAgentTaskAsync(new AgentTask("custom", Guid.NewGuid(), null, false, null, Path.Combine(_root, "missing"), null));
        Assert.Equal("failed", result.Status);
    }
}

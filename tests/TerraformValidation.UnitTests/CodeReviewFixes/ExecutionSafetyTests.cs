using System.Net;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Aws;
using TerraformValidation.Infrastructure.Execution;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests.CodeReviewFixes;

/// <summary>Working copies, process handling, URL and path guards, and agent command validation.</summary>
public class ExecutionSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tfvp-tests " + Guid.NewGuid().ToString("N")[..8]); // note the space

    public ExecutionSafetyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // ---- cloud block removal -------------------------------------------------------------------

    [Fact]
    public void RemoveCloudBlock_RemovesOnlyTheBlock_IgnoringBracesInStringsAndComments()
    {
        const string tf = "terraform {\n  cloud {\n    organization = \"acme } { \"\n    # comment with }\n    workspaces { name = \"x\" }\n  }\n  required_version = \">= 1.0\"\n}\n";
        var result = TerraformWorkingDirectory.RemoveCloudBlock(tf);
        Assert.DoesNotContain("cloud", result);
        Assert.Contains("required_version", result);
        Assert.Equal(result.Count(c => c == '{'), result.Count(c => c == '}'));
    }

    [Fact]
    public void RemoveCloudBlock_LeavesOtherUsesOfTheWordAlone()
    {
        const string tf = "resource \"aws_s3_bucket\" \"b\" {\n  bucket = \"my-cloud {bucket}\"\n}\n# cloud {\n";
        Assert.Equal(tf, TerraformWorkingDirectory.RemoveCloudBlock(tf));
    }

    // ---- working copy --------------------------------------------------------------------------

    [Fact]
    public void Prepare_MirrorsSource_RemovesDeletedFiles_KeepsTerraformFiles_AndNeverTouchesSource()
    {
        var source = Path.Combine(_root, "src dir");
        var work = Path.Combine(_root, "work");
        Directory.CreateDirectory(Path.Combine(source, "modules", "net"));
        File.WriteAllText(Path.Combine(source, "main.tf"), "terraform {\n  cloud {\n    organization = \"x\"\n  }\n}\n");
        File.WriteAllText(Path.Combine(source, "old.tf"), "# will be deleted");
        File.WriteAllText(Path.Combine(source, ".terraform.lock.hcl"), "# lock");
        File.WriteAllText(Path.Combine(source, "modules", "net", "main.tf"), "# module");

        TerraformWorkingDirectory.Prepare(source, work, localStack: false, null);
        Assert.True(File.Exists(Path.Combine(work, ".terraform.lock.hcl")));
        Assert.True(File.Exists(Path.Combine(work, "modules", "net", "main.tf")));
        Assert.DoesNotContain("cloud", File.ReadAllText(Path.Combine(work, "main.tf")));
        Assert.Contains("cloud", File.ReadAllText(Path.Combine(source, "main.tf"))); // user's file untouched

        // Terraform's own files in the copy survive a re-sync; files deleted from the source do not.
        File.WriteAllText(Path.Combine(work, "tfplan-abc"), "plan");
        File.WriteAllText(Path.Combine(work, "terraform.tfstate"), "{}");
        Directory.CreateDirectory(Path.Combine(work, ".terraform"));
        File.Delete(Path.Combine(source, "old.tf"));
        TerraformWorkingDirectory.Prepare(source, work, localStack: false, null);

        Assert.False(File.Exists(Path.Combine(work, "old.tf")));
        Assert.True(File.Exists(Path.Combine(work, "tfplan-abc")));
        Assert.True(File.Exists(Path.Combine(work, "terraform.tfstate")));
        Assert.True(Directory.Exists(Path.Combine(work, ".terraform")));
    }

    [Fact]
    public void Prepare_LocalStack_UsesOverrideForExistingProvider_AndNeverCopiesRealState()
    {
        var source = Path.Combine(_root, "src");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "main.tf"), "provider \"aws\" {\n  region = \"eu-west-1\"\n}\n");
        File.WriteAllText(Path.Combine(source, "terraform.tfstate"), "{\"real\":true}");

        var work = Path.Combine(_root, "work-ls");
        TerraformWorkingDirectory.Prepare(source, work, localStack: true, new LocalStackConfig { Endpoint = "http://localhost:4566", Region = "us-east-1" });

        Assert.True(File.Exists(Path.Combine(work, TerraformWorkingDirectory.LocalStackOverrideFile)));
        Assert.False(File.Exists(Path.Combine(work, "terraform.tfstate")));
        Assert.Contains("http://localhost:4566", File.ReadAllText(Path.Combine(work, TerraformWorkingDirectory.LocalStackOverrideFile)));
    }

    [Fact]
    public void Prepare_LocalStack_AddsProviderWhenOnlyAliasedProvidersExist()
    {
        var source = Path.Combine(_root, "src-alias");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "main.tf"), "provider \"aws\" {\n  alias  = \"east\"\n  region = \"us-east-1\"\n}\n");
        var work = Path.Combine(_root, "work-alias");
        TerraformWorkingDirectory.Prepare(source, work, localStack: true, new LocalStackConfig());
        Assert.True(File.Exists(Path.Combine(work, TerraformWorkingDirectory.LocalStackProviderFile)));
    }

    [Fact]
    public void PlanFiles_AreStoredPerRun()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.NotEqual(TerraformWorkingDirectory.PlanFileName(a), TerraformWorkingDirectory.PlanFileName(b));
        Assert.NotEqual(
            TerraformWorkingDirectory.PathFor(_root, Guid.Empty, a, false),
            TerraformWorkingDirectory.PathFor(_root, Guid.Empty, a, true));
    }

    [Fact]
    public void ResolveVarFile_AcceptsFilesInsideTheSource_RejectsOthers()
    {
        var source = Path.Combine(_root, "vars");
        var work = Path.Combine(_root, "vars-work");
        Directory.CreateDirectory(Path.Combine(source, "env"));
        Directory.CreateDirectory(Path.Combine(work, "env"));
        File.WriteAllText(Path.Combine(work, "env", "dev.tfvars.json"), "{}");

        Assert.Equal(Path.Combine("env", "dev.tfvars.json"), TerraformCli.ResolveVarFile(Path.Combine(source, "env", "dev.tfvars.json"), source, work));
        Assert.Equal(Path.Combine("env", "dev.tfvars.json"), TerraformCli.ResolveVarFile("env/dev.tfvars.json", source, work));
        Assert.Null(TerraformCli.ResolveVarFile(Path.Combine(_root, "elsewhere.tfvars.json"), source, work));
        Assert.Null(TerraformCli.ResolveVarFile("../vars-work/env/dev.tfvars.json", source, work));
    }

    // ---- process runner ------------------------------------------------------------------------

    private static (string File, string[] Args) Shell(string windows, string unix) =>
        OperatingSystem.IsWindows() ? ("cmd.exe", new[] { "/c", windows }) : ("/bin/sh", new[] { "-c", unix });

    [Fact]
    public async Task ProcessRunner_KeepsDrainingOutputBeyondTheCap()
    {
        // ~2 MB of output with a 64 KB cap: the old reader stopped reading and the process blocked.
        var (file, args) = Shell("for /L %i in (1,1,40000) do @echo 0123456789012345678901234567890123456789012345",
                                 "i=0; while [ $i -lt 40000 ]; do echo 0123456789012345678901234567890123456789012345; i=$((i+1)); done");
        var result = await TerraformProcessRunner.RunAsync(file, args, _root, timeoutMs: 60_000, maxStdoutChars: 64 * 1024);
        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.True(result.StdoutTruncated);
    }

    [Fact]
    public async Task ProcessRunner_KillsTheProcessOnTimeout()
    {
        var (file, args) = Shell("ping -n 30 127.0.0.1 >nul", "sleep 30");
        var started = DateTime.UtcNow;
        var result = await TerraformProcessRunner.RunAsync(file, args, _root, timeoutMs: 1_000);
        Assert.True(result.TimedOut);
        Assert.False(result.Succeeded);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task ProcessRunner_PassesArgumentsWithSpacesIntact()
    {
        // The old analyzer built "--chdir=C:\Creative Work\..." without quotes, splitting the path.
        var dirWithSpace = Path.Combine(_root, "a b");
        Directory.CreateDirectory(dirWithSpace);
        File.WriteAllText(Path.Combine(dirWithSpace, "inside.txt"), "x");
        var (file, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "dir", "/b", dirWithSpace })
            : ("/bin/ls", new[] { dirWithSpace });
        var result = await TerraformProcessRunner.RunAsync(file, args, _root, timeoutMs: 30_000);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("inside.txt", result.Stdout);
    }

    [Fact]
    public async Task StaticAnalyzer_MissingTools_IsNeverReportedAsClean()
    {
        var analyzer = new StaticAnalyzer(Microsoft.Extensions.Options.Options.Create(new StaticAnalysisConfig
        {
            TflintPath = "tflint-not-installed-" + Guid.NewGuid().ToString("N"),
            CheckovPath = "checkov-not-installed-" + Guid.NewGuid().ToString("N"),
        }));
        var result = await analyzer.AnalyzeAsync(_root);
        Assert.False(result.Clean);
        Assert.False(result.HasCriticalFindings);
        Assert.Equal(2, result.Notices!.Count);
    }

    // ---- outbound URLs, paths, agent ----------------------------------------------------------

    [Theory]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void OutboundUrlGuard_ClassifiesAddresses(string ip, bool expectedPublic) =>
        Assert.Equal(expectedPublic, OutboundUrlGuard.IsPublicAddress(IPAddress.Parse(ip)));

    [Fact]
    public async Task OutboundUrlGuard_RejectsNonHttpAndLiteralPrivateHosts()
    {
        Assert.False(await OutboundUrlGuard.IsSafeAsync("file:///etc/passwd"));
        Assert.False(await OutboundUrlGuard.IsSafeAsync("http://169.254.169.254/latest/meta-data"));
        Assert.False(await OutboundUrlGuard.IsSafeAsync("http://[fd00::5]/hook"));
        Assert.False(await OutboundUrlGuard.IsSafeAsync("http://localhost:8080/"));
    }

    [Theory]
    [InlineData("main.tf", true)]
    [InlineData("modules/net/vars.tfvars", true)]
    [InlineData("../other/main.tf", false)]
    [InlineData(".terraform/providers/x.tf", false)]
    [InlineData("_platform_localstack_override.tf", false)]
    [InlineData("script.sh", false)]
    public void Agent_EditablePaths(string relative, bool allowed)
    {
        var path = AiService.ResolveEditablePath(_root, relative, out var error);
        Assert.Equal(allowed, path is not null);
        Assert.Equal(allowed, error is null);
    }

    [Fact]
    public void Agent_AbsolutePathsAreRejected() =>
        Assert.Null(AiService.ResolveEditablePath(_root, Path.Combine(_root, "main.tf"), out _));

    [Theory]
    [InlineData("terraform plan", true)]
    [InlineData("terraform state list", true)]
    [InlineData("terraform import aws_s3_bucket.logs my-logs", true)]
    [InlineData("terraform apply", false)]
    [InlineData("terraform destroy", false)]
    [InlineData("terraform state rm aws_s3_bucket.logs", false)]
    [InlineData("terraform -chdir=/etc plan", false)]
    [InlineData("terraform plan -out=/tmp/x", false)]
    [InlineData("terraform plan -var-file=../../secrets.tfvars", false)]
    [InlineData("terraform plan; rm -rf /", false)]
    [InlineData("terraform import aws_s3_bucket.x ../../etc", false)]
    [InlineData("bash -c ls", false)]
    public void Agent_CommandValidation(string command, bool allowed)
    {
        var (args, error) = AiService.ParseAgentCommand(command);
        Assert.Equal(allowed, args is not null);
        Assert.Equal(allowed, error is null);
    }

    [Fact]
    public void Agent_PlanAndImportNeverWaitForInput()
    {
        var (args, _) = AiService.ParseAgentCommand("terraform plan");
        Assert.Contains("-input=false", args!);
        Assert.Contains("-no-color", args!);
    }

    [Theory]
    [InlineData("""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"sts:AssumeRole"}]}""", true)]
    [InlineData("""{"Statement":[{"Effect":"Allow","Principal":{"AWS":["arn:aws:iam::1:root","*"]}}]}""", true)]
    [InlineData("""{"Statement":[{"Effect":"Allow","Principal":{"Service":"lambda.amazonaws.com"}}]}""", false)]
    [InlineData("""{"Statement":[{"Effect":"Deny","Principal":"*"}]}""", false)]
    public void Scanner_DetectsWildcardTrustPolicies(string policy, bool expected) =>
        Assert.Equal(expected, AwsResourceScanner.TrustPolicyAllowsAnyPrincipal(policy));

    [Fact]
    public void Git_RemoteUrlNeverContainsToken_AndAuthGoesThroughEnvironment()
    {
        var url = GitCloneService.BuildRemoteUrl("github", "https://github.com/acme/infra");
        Assert.Equal("https://github.com/acme/infra.git", url);

        var env = GitCloneService.AuthEnvironment("github", "ghp_secret_token_value");
        Assert.DoesNotContain(env.Values, v => v.Contains("ghp_secret_token_value"));
        Assert.Contains(env, kv => kv.Value.StartsWith("Authorization: Basic "));
        Assert.Equal("0", env["GIT_TERMINAL_PROMPT"]);
    }
}

using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace TerraformValidation.Tests.Unit.Ci;

/// <summary>
/// Static smoke assertions over the security and supply-chain CI workflow
/// definitions in <c>.github/workflows</c>. These guard against a workflow
/// being deleted, renamed, or edited into an invalid or empty shape.
///
/// Validates: Requirements 17.1, 17.2, 17.3, 17.4, 17.5
/// </summary>
public class CiWorkflowSmokeTests
{
    private const string CodeQlWorkflow = "codeql.yml";
    private const string DependencyScanWorkflow = "dependency-scan.yml";
    private const string ContainerScanWorkflow = "container-scan.yml";
    private const string IacScanWorkflow = "iac-scan.yml";
    private const string SbomWorkflow = "sbom.yml";

    public static TheoryData<string> RequiredWorkflows =>
    [
        CodeQlWorkflow,
        DependencyScanWorkflow,
        ContainerScanWorkflow,
        IacScanWorkflow,
        SbomWorkflow,
    ];

    // ---------------------------------------------------------------- general

    [Theory]
    [MemberData(nameof(RequiredWorkflows))]
    public void RequiredWorkflow_Exists(string fileName)
    {
        var path = Path.Combine(WorkflowsDirectory, fileName);

        Assert.True(File.Exists(path), $"Expected CI workflow '{fileName}' at {path}");
    }

    [Theory]
    [MemberData(nameof(RequiredWorkflows))]
    public void RequiredWorkflow_IsValidYamlWithTriggersAndJobs(string fileName)
    {
        var root = LoadWorkflow(fileName);

        Assert.False(
            string.IsNullOrWhiteSpace(Scalar(root, "name")),
            $"{fileName}: missing workflow name");
        Assert.True(
            TryGetChild(root, "on", out _),
            $"{fileName}: missing 'on' triggers");

        var jobs = Jobs(fileName, root);
        Assert.NotEmpty(jobs.Children);
    }

    [Theory]
    [MemberData(nameof(RequiredWorkflows))]
    public void RequiredWorkflow_EveryJobIsRunnable(string fileName)
    {
        var jobs = Jobs(fileName, LoadWorkflow(fileName));

        foreach (var (key, value) in jobs.Children)
        {
            var jobId = ((YamlScalarNode)key).Value!;
            var job = Assert.IsType<YamlMappingNode>(value);

            Assert.False(
                string.IsNullOrWhiteSpace(Scalar(job, "runs-on")),
                $"{fileName}: job '{jobId}' has no 'runs-on'");

            Assert.True(
                TryGetChild(job, "steps", out var stepsNode),
                $"{fileName}: job '{jobId}' has no 'steps'");

            var steps = Assert.IsType<YamlSequenceNode>(stepsNode);
            Assert.NotEmpty(steps.Children);

            foreach (var stepNode in steps.Children)
            {
                var step = Assert.IsType<YamlMappingNode>(stepNode);
                var runnable = TryGetChild(step, "uses", out _) || TryGetChild(step, "run", out _);

                Assert.True(
                    runnable,
                    $"{fileName}: job '{jobId}' has a step with neither 'uses' nor 'run'");
            }
        }
    }

    // -------------------------------------------------- 17.1 CodeQL SAST scan

    [Fact]
    public void CodeQlWorkflow_HasAnalyzeJobRunningOnPullRequests()
    {
        var root = LoadWorkflow(CodeQlWorkflow);

        Assert.True(TryGetChild(root, "on", out var onNode), $"{CodeQlWorkflow}: missing 'on' triggers");
        var triggers = Assert.IsType<YamlMappingNode>(onNode);
        Assert.True(
            TryGetChild(triggers, "pull_request", out _),
            $"{CodeQlWorkflow}: CodeQL must run on pull requests (Requirement 17.1)");

        var analyze = Flatten(Job(CodeQlWorkflow, root, "analyze"));

        Assert.Contains("github/codeql-action/init", analyze, StringComparison.Ordinal);
        Assert.Contains("github/codeql-action/analyze", analyze, StringComparison.Ordinal);
        Assert.Contains("csharp", analyze, StringComparison.Ordinal);
    }

    // -------------------------------------------- 17.2 dependency scan (both)

    [Fact]
    public void DependencyScanWorkflow_HasNuGetAndNpmJobs()
    {
        var root = LoadWorkflow(DependencyScanWorkflow);

        var nuget = Flatten(Job(DependencyScanWorkflow, root, "nuget"));
        Assert.Contains("dotnet list", nuget, StringComparison.Ordinal);
        Assert.Contains("--vulnerable", nuget, StringComparison.Ordinal);

        var npm = Flatten(Job(DependencyScanWorkflow, root, "npm"));
        Assert.Contains("npm audit", npm, StringComparison.Ordinal);
    }

    // ------------------------------------------------ 17.3 container scanning

    [Fact]
    public void ContainerScanWorkflow_HasTrivyImageScanJob()
    {
        var root = LoadWorkflow(ContainerScanWorkflow);

        var scan = Flatten(Job(ContainerScanWorkflow, root, "scan-image"));

        Assert.Contains("trivy-action", scan, StringComparison.Ordinal);
        Assert.Contains("deploy/Dockerfile", scan, StringComparison.Ordinal);
    }

    // ------------------------------------------------------ 17.4 IaC scanning

    [Fact]
    public void IacScanWorkflow_HasCheckovOrTfsecJob()
    {
        var root = LoadWorkflow(IacScanWorkflow);
        var jobIds = Jobs(IacScanWorkflow, root).Children.Keys
            .Cast<YamlScalarNode>()
            .Select(key => key.Value!)
            .ToArray();

        Assert.True(
            jobIds.Contains("checkov") || jobIds.Contains("tfsec"),
            $"{IacScanWorkflow}: expected a checkov or tfsec job (Requirement 17.4), found: {string.Join(", ", jobIds)}");

        if (jobIds.Contains("checkov"))
        {
            Assert.Contains("checkov", Flatten(Job(IacScanWorkflow, root, "checkov")), StringComparison.Ordinal);
        }

        if (jobIds.Contains("tfsec"))
        {
            Assert.Contains("tfsec", Flatten(Job(IacScanWorkflow, root, "tfsec")), StringComparison.Ordinal);
        }
    }

    // --------------------------------------------------- 17.5 SBOM generation

    [Fact]
    public void SbomWorkflow_GeneratesCycloneDxSbomsForBuildArtifacts()
    {
        var root = LoadWorkflow(SbomWorkflow);

        var backend = Flatten(Job(SbomWorkflow, root, "backend-sbom"));
        Assert.Contains("sbom-action", backend, StringComparison.Ordinal);
        Assert.Contains("cyclonedx-json", backend, StringComparison.Ordinal);
        Assert.Contains("dotnet publish", backend, StringComparison.Ordinal);

        var frontend = Flatten(Job(SbomWorkflow, root, "frontend-sbom"));
        Assert.Contains("sbom-action", frontend, StringComparison.Ordinal);
        Assert.Contains("cyclonedx-json", frontend, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------- test infra

    private static string RepositoryRoot { get; } = LocateRepositoryRoot();

    private static string WorkflowsDirectory { get; } =
        Path.Combine(RepositoryRoot, ".github", "workflows");

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".github", "workflows")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate the repository root (no '.github/workflows' above {AppContext.BaseDirectory}).");
    }

    private static YamlMappingNode LoadWorkflow(string fileName)
    {
        var path = Path.Combine(WorkflowsDirectory, fileName);
        Assert.True(File.Exists(path), $"Expected CI workflow '{fileName}' at {path}");

        var stream = new YamlStream();
        try
        {
            using var reader = new StreamReader(path);
            stream.Load(reader);
        }
        catch (YamlException ex)
        {
            Assert.Fail($"{fileName} is not valid YAML: {ex.Message}");
        }

        var document = Assert.Single(stream.Documents);
        return Assert.IsType<YamlMappingNode>(document.RootNode);
    }

    private static YamlMappingNode Jobs(string fileName, YamlMappingNode root)
    {
        Assert.True(TryGetChild(root, "jobs", out var jobs), $"{fileName}: missing 'jobs'");

        return Assert.IsType<YamlMappingNode>(jobs);
    }

    private static YamlMappingNode Job(string fileName, YamlMappingNode root, string jobId)
    {
        var jobs = Jobs(fileName, root);

        Assert.True(
            TryGetChild(jobs, jobId, out var job),
            $"{fileName}: missing required job '{jobId}'");

        return Assert.IsType<YamlMappingNode>(job);
    }

    /// <summary>
    /// Looks a mapping child up by its scalar key text, avoiding reliance on
    /// YAML node tag/anchor equality semantics.
    /// </summary>
    private static bool TryGetChild(YamlMappingNode mapping, string key, out YamlNode value)
    {
        foreach (var (candidate, child) in mapping.Children)
        {
            if (candidate is YamlScalarNode scalar &&
                string.Equals(scalar.Value, key, StringComparison.Ordinal))
            {
                value = child;
                return true;
            }
        }

        value = null!;
        return false;
    }

    private static string? Scalar(YamlMappingNode node, string key) =>
        TryGetChild(node, key, out var value) ? (value as YamlScalarNode)?.Value : null;

    /// <summary>
    /// Concatenates every scalar under <paramref name="node"/> so step
    /// <c>uses:</c> references and inline <c>run:</c> scripts can be asserted
    /// on without depending on step ordering.
    /// </summary>
    private static string Flatten(YamlNode node)
    {
        var builder = new StringBuilder();
        Append(node, builder);
        return builder.ToString();

        static void Append(YamlNode current, StringBuilder builder)
        {
            switch (current)
            {
                case YamlScalarNode scalar:
                    builder.Append(scalar.Value).Append('\n');
                    break;
                case YamlSequenceNode sequence:
                    foreach (var child in sequence.Children)
                    {
                        Append(child, builder);
                    }

                    break;
                case YamlMappingNode mapping:
                    foreach (var (key, value) in mapping.Children)
                    {
                        Append(key, builder);
                        Append(value, builder);
                    }

                    break;
            }
        }
    }
}

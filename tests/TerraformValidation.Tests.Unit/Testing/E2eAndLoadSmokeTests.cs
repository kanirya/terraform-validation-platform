using System.Text.RegularExpressions;

namespace TerraformValidation.Tests.Unit.Testing;

/// <summary>
/// Static smoke assertions over the automated test assets shipped with the platform: the
/// Playwright suite under <c>e2e/</c> and the k6 load scripts under <c>load/</c>.
///
/// Neither suite can execute inside the unit-test pass — Playwright needs a running platform
/// instance and k6 needs its own binary — so this check verifies the assets exist and are wired
/// to produce results:
/// <list type="bullet">
///   <item>every required E2E flow has a spec file, and the Playwright config declares reporters
///   that emit an explicit pass/fail result (console <c>list</c> plus JUnit/JSON/HTML artifacts)</item>
///   <item>every k6 script declares <c>options</c> with <c>thresholds</c> and exports
///   <c>handleSummary</c>, which is what emits throughput, latency, and error-rate results</item>
/// </list>
///
/// Validates: Requirements 18.2, 18.4
/// </summary>
public class E2eAndLoadSmokeTests
{
    private static readonly string[] ExpectedE2eSpecs =
    [
        "login.spec.ts",
        "workspace-create.spec.ts",
        "run-trigger.spec.ts",
        "editor.spec.ts",
    ];

    private static readonly string[] ExpectedLoadScripts =
    [
        "smoke.js",
        "api-read.js",
        "run-trigger.js",
        "workspace-lifecycle.js",
    ];

    /// <summary>Reporters that make a Playwright run's outcome visible to a human and to CI.</summary>
    private static readonly string[] RequiredReporters = ["list", "junit", "json", "html"];

    public static TheoryData<string> RequiredE2eSpecs => [.. ExpectedE2eSpecs];

    public static TheoryData<string> RequiredLoadScripts => [.. ExpectedLoadScripts];

    // ------------------------------------------------- Playwright E2E (Req 18.2)

    [Theory]
    [MemberData(nameof(RequiredE2eSpecs))]
    public void RequiredE2eSpec_ExistsAndDeclaresTests(string specFile)
    {
        var content = ReadRepositoryFile("e2e", "specs", specFile);

        Assert.Contains("@playwright/test", content, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\btest(\.\w+)?\s*\(", RegexOptions.Multiline), content);
    }

    [Fact]
    public void E2eSpecDirectory_ContainsExactlyTheRequiredFlows()
    {
        var specDirectory = Path.Combine(RepositoryRoot, "e2e", "specs");
        Assert.True(Directory.Exists(specDirectory), $"Expected the Playwright spec directory at {specDirectory}");

        var actual = Directory
            .GetFiles(specDirectory, "*.spec.ts", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ExpectedE2eSpecs.OrderBy(name => name, StringComparer.Ordinal).ToArray(), actual);
    }

    [Fact]
    public void PlaywrightConfig_IsRunnableAgainstTheSpecDirectory()
    {
        var config = ReadRepositoryFile("e2e", "playwright.config.ts");

        Assert.Contains("defineConfig", config, StringComparison.Ordinal);
        // testDir must point at the directory the specs actually live in; otherwise
        // `playwright test` finds nothing and reports a vacuous success.
        Assert.Matches(new Regex(@"testDir:\s*'\./specs'"), config);

        // The npm entry point CI invokes.
        var package = ReadRepositoryFile("e2e", "package.json");
        Assert.Contains("\"test\": \"playwright test\"", package, StringComparison.Ordinal);
        Assert.Contains("@playwright/test", package, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaywrightConfig_DeclaresReportersThatProducePassFailResults()
    {
        var reporters = ExtractReporterBlock(ReadRepositoryFile("e2e", "playwright.config.ts"));

        foreach (var reporter in RequiredReporters)
        {
            Assert.Contains($"['{reporter}'", reporters, StringComparison.Ordinal);
        }

        // Machine-readable artifacts need explicit output paths so CI can ingest them.
        Assert.Contains("reports/junit.xml", reporters, StringComparison.Ordinal);
        Assert.Contains("reports/results.json", reporters, StringComparison.Ordinal);
    }

    // ------------------------------------------------- k6 load scripts (Req 18.4)

    [Theory]
    [MemberData(nameof(RequiredLoadScripts))]
    public void RequiredLoadScript_DeclaresOptionsWithThresholdsAndDrivesLoad(string scriptFile)
    {
        var script = ReadRepositoryFile("load", scriptFile);

        // `export const options` carrying thresholds is what turns the latency and error-rate
        // budgets into a pass/fail verdict in the k6 summary.
        Assert.Matches(new Regex(@"export\s+const\s+options\s*=", RegexOptions.Multiline), script);
        Assert.Matches(new Regex(@"thresholds:\s*baseThresholds\(", RegexOptions.Multiline), script);

        // Something must actually generate the load, and it must go through the shared API client
        // so requests land in the throughput/latency/error metrics.
        Assert.Matches(new Regex(@"export\s+default\s+function", RegexOptions.Multiline), script);
        Assert.Contains("./lib/client.js", script, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RequiredLoadScripts))]
    public void RequiredLoadScript_ExportsHandleSummaryForReporting(string scriptFile)
    {
        var script = ReadRepositoryFile("load", scriptFile);

        Assert.Matches(
            new Regex(
                @"export\s+(const\s+handleSummary\s*=|function\s+handleSummary\s*\()",
                RegexOptions.Multiline),
            script);

        // The shared helper renders throughput / latency / error rate; a script that rolls its own
        // handler must still pull the reporting module in.
        Assert.Contains("./lib/summary.js", script, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadDirectory_ContainsExactlyTheRequiredScriptsAndSharedHelpers()
    {
        var loadDirectory = Path.Combine(RepositoryRoot, "load");
        Assert.True(Directory.Exists(loadDirectory), $"Expected the k6 script directory at {loadDirectory}");

        var actual = Directory
            .GetFiles(loadDirectory, "*.js", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ExpectedLoadScripts.OrderBy(name => name, StringComparer.Ordinal).ToArray(), actual);

        foreach (var helper in new[] { "config.js", "client.js", "metrics.js", "summary.js" })
        {
            var path = Path.Combine(loadDirectory, "lib", helper);
            Assert.True(File.Exists(path), $"Expected shared k6 helper '{helper}' at {path}");
        }
    }

    [Fact]
    public void SharedSummaryHelper_ReportsThroughputLatencyAndErrorRate()
    {
        var summary = ReadRepositoryFile("load", "lib", "summary.js");

        // The report lines that satisfy Requirement 18.4.
        Assert.Contains("throughput", summary, StringComparison.Ordinal);
        Assert.Contains("error rate", summary, StringComparison.Ordinal);
        Assert.Contains("p(95)", summary, StringComparison.Ordinal);
        Assert.Contains("p(99)", summary, StringComparison.Ordinal);

        // handleSummary factory plus a JSON artifact for CI to archive.
        Assert.Matches(new Regex(@"export\s+function\s+summaryHandler\s*\(", RegexOptions.Multiline), summary);
        Assert.Contains("-summary.json", summary, StringComparison.Ordinal);

        var config = ReadRepositoryFile("load", "lib", "config.js");
        Assert.Matches(new Regex(@"export\s+function\s+baseThresholds\s*\(", RegexOptions.Multiline), config);
        Assert.Contains("api_error_rate", config, StringComparison.Ordinal);
        Assert.Contains("api_latency_ms", config, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadReadme_DocumentsHowToRunEveryScript()
    {
        var readme = ReadRepositoryFile("load", "README.md");

        Assert.Contains("k6 run", readme, StringComparison.Ordinal);
        foreach (var script in ExpectedLoadScripts)
        {
            Assert.Contains(script, readme, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------- test infra

    private static string RepositoryRoot { get; } = LocateRepositoryRoot();

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (directory.GetFiles("TerraformValidation.slnx").Length > 0)
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not locate the repository root (no 'TerraformValidation.slnx' found above " +
            $"{AppContext.BaseDirectory}).");
    }

    private static string ReadRepositoryFile(params string[] relativeParts)
    {
        var path = Path.Combine([RepositoryRoot, .. relativeParts]);
        Assert.True(File.Exists(path), $"Expected file at {path}");

        return File.ReadAllText(path);
    }

    private static string ExtractReporterBlock(string config)
    {
        var match = Regex.Match(config, @"reporter:\s*\[(?<body>.*?)\n\s*\],", RegexOptions.Singleline);
        Assert.True(match.Success, "playwright.config.ts must declare a 'reporter: [ ... ]' array.");

        return match.Groups["body"].Value;
    }
}

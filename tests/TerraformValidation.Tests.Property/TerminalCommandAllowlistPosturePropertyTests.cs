using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 22: Terminal command allowlist posture
///
/// For any command string, the PTY sandbox permits execution <b>if and only if</b> the command's
/// base program is on the <c>Command_Allow_List</c>; everything else is denied by default.
///
/// This property is the <em>default-deny posture</em> view of the allow-list required by
/// Requirement 20.2 (the vscode-grade-editor feature separately pins the iff-membership
/// decision itself). It exercises the two production entry points together:
/// <list type="bullet">
///   <item><see cref="PtySessionRegistry.IsCommandAllowed"/> — the pure admission decision, and</item>
///   <item><see cref="TerminalCommandGate.Evaluate"/> — the gate the terminal bridge consults at
///   every command submission, whose denial reason must name the rejected program so the client
///   sees an auditable explanation.</item>
/// </list>
///
/// The generator decorates each program identity with directory prefixes, quoting, executable
/// extensions (<c>.exe/.bat/.cmd/.com</c>, any case), and case variations so the posture is
/// asserted across all the spellings an attacker could try; denied programs are drawn from a
/// pool disjoint from the configured allow-list, so no decoration can canonicalize onto an
/// allow-listed identity. Blank/unparseable command lines are expected to be denied while a
/// restriction is in effect, and a <c>null</c>/empty allow-list (the shipped default, see
/// <see cref="TerminalRuntimeConfig.AllowList"/>) imposes no restriction.
///
/// Validates: Requirements 20.2
/// </summary>
public class TerminalCommandAllowlistPosturePropertyTests
{
    /// <summary>Canonical program identities eligible for the allow-list.</summary>
    private static readonly string[] AllowablePool =
        { "terraform", "git", "ls", "bash", "python" };

    /// <summary>
    /// Canonical program identities that are never placed on the allow-list, so every command
    /// built from them must be denied by the default-deny posture.
    /// </summary>
    private static readonly string[] NeverAllowedPool =
        { "rm", "curl", "wget", "nc", "sudo", "chmod", "ssh", "powershell", "dd", "mkfs" };

    /// <summary>Directory prefixes with no embedded whitespace (safe for an unquoted program token).</summary>
    private static readonly string[] SpacelessDirs =
        { "", "bin/", "/usr/bin/", "/usr/local/bin/", "./", "..\\tools\\", "C:\\tools\\" };

    /// <summary>Directory prefixes usable inside a quoted program token or an allow-list entry.</summary>
    private static readonly string[] SpacedDirs =
        { "", "bin/", "/usr/bin/", "./", "C:\\Program Files\\bin\\", "my dir/nested/" };

    /// <summary>Recognized executable extensions (mixed case included) that canonicalization strips.</summary>
    private static readonly string[] Exts =
        { "", ".exe", ".bat", ".cmd", ".com", ".EXE", ".Cmd" };

    /// <summary>Argument suffixes containing no path-like token, so path confinement never interferes.</summary>
    private static readonly string[] PathFreeArgs =
        { "", " plan", " -v", " --help", " version", " status --short" };

    private static readonly IWorkspacePathResolver PathResolver = new WorkspacePathResolver();

    private static readonly string WorkspaceDirectory =
        Path.Combine(Path.GetTempPath(), "terminal-allowlist-posture", "ws");

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 22")]
    public FsCheck.Property SandboxPermitsOnlyAllowlistedCommands_AndDeniesEverythingElse()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var actual = PtySessionRegistry.IsCommandAllowed(scenario.AllowList, scenario.CommandLine);

            Assert.True(
                actual == scenario.ExpectedAllowed,
                $"expected allowed={scenario.ExpectedAllowed} for [{scenario.Kind}] command " +
                $"'{scenario.CommandLine}' against allow-list " +
                $"[{(scenario.AllowList is null ? "<null>" : string.Join(", ", scenario.AllowList))}], " +
                $"but the sandbox returned {actual}");

            var gate = new TerminalCommandGate(scenario.AllowList, WorkspaceDirectory, PathResolver);
            var (gateAllowed, reason) = gate.Evaluate(scenario.CommandLine);

            if (scenario.ExpectedAllowed)
            {
                // Allow-listed (or unrestricted) commands carry only path-free arguments here, so
                // the gate's confinement stage cannot be the reason for a denial.
                Assert.True(gateAllowed, $"gate denied a permitted command '{scenario.CommandLine}': {reason}");
                Assert.Equal(string.Empty, reason);
            }
            else if (!string.IsNullOrWhiteSpace(scenario.CommandLine))
            {
                // Default-deny: the gate refuses the command and explains itself by naming the program.
                var program = PtySessionRegistry.ExtractBaseProgram(scenario.CommandLine)!;

                Assert.False(gateAllowed, $"gate permitted a non-allow-listed command '{scenario.CommandLine}'");
                Assert.False(
                    string.IsNullOrWhiteSpace(reason),
                    $"gate denied '{scenario.CommandLine}' without a client-facing reason");
                Assert.Contains(program, reason, StringComparison.Ordinal);
            }

            return true.ToProperty().Label(
                $"kind={scenario.Kind}, restricted={scenario.AllowList is { Count: > 0 }}, allowed={actual}");
        });
    }

    /// <summary>
    /// The shipped configuration default is an empty allow-list, i.e. no restriction. This pins the
    /// "permit-all when unconfigured" half of the posture to the value operators actually ship with.
    /// </summary>
    [Fact]
    public void ShippedDefaultAllowListImposesNoRestriction()
    {
        var shipped = new TerminalRuntimeConfig().AllowList;

        Assert.Empty(shipped);
        Assert.True(PtySessionRegistry.IsCommandAllowed(shipped, "rm -rf /"));
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private sealed record CommandCase(string CommandLine, bool OnAllowList, string Kind);

    private sealed record Scenario(
        IReadOnlyList<string>? AllowList,
        string CommandLine,
        bool ExpectedAllowed,
        string Kind);

    private static Gen<Scenario> ScenarioGen() =>
        IncludedGen().SelectMany(included =>
        Gen.Choose(0, 5).SelectMany(offset =>
        Gen.Choose(0, 9).SelectMany(restrictionRoll =>
        CommandGen(included).Select(cmd =>
        {
            // 0-6: allow-list enforced. 7-8: null allow-list. 9: empty allow-list.
            var enforced = restrictionRoll <= 6;
            IReadOnlyList<string>? allowList = enforced
                ? BuildAllowListEntries(included, offset)
                : restrictionRoll <= 8 ? null : Array.Empty<string>();

            // Oracle: unrestricted => permit all; restricted => permit only allow-listed programs
            // (a blank/unparseable command line has no program to admit, so it is denied).
            var expected = !enforced
                || (cmd.OnAllowList && !string.IsNullOrWhiteSpace(cmd.CommandLine));

            return new Scenario(
                allowList,
                cmd.CommandLine,
                expected,
                enforced ? cmd.Kind : $"{cmd.Kind}/unrestricted");
        }))));

    /// <summary>A non-empty subset of <see cref="AllowablePool"/> to configure as the allow-list.</summary>
    private static Gen<string[]> IncludedGen() =>
        Gen.ListOf(Gen.Elements(true, false), AllowablePool.Length).SelectMany(bits =>
        Gen.Choose(0, AllowablePool.Length - 1).Select(fallback =>
        {
            var included = AllowablePool.Where((_, i) => bits[i]).ToArray();
            return included.Length > 0 ? included : new[] { AllowablePool[fallback] };
        }));

    /// <summary>
    /// Decorates each included identity (per-entry directory/case/extension variation) and appends a
    /// blank entry on even offsets, which the sandbox must skip rather than treat as a wildcard.
    /// </summary>
    private static IReadOnlyList<string> BuildAllowListEntries(string[] included, int offset)
    {
        var entries = included
            .Select((name, i) => Decorate(
                name,
                SpacedDirs[(i + offset) % SpacedDirs.Length],
                (i + offset) % 3,
                Exts[(i + offset) % Exts.Length]))
            .ToList();

        if (offset % 2 == 0)
        {
            entries.Add("   ");
        }

        return entries;
    }

    private static Gen<CommandCase> CommandGen(string[] included) =>
        Gen.Choose(0, 9).SelectMany(roll =>
            roll <= 4 ? AllowedCommandGen(included)
            : roll <= 8 ? DeniedCommandGen(included)
            : BlankCommandGen());

    private static Gen<CommandCase> AllowedCommandGen(string[] included) =>
        Gen.Elements(included).SelectMany(name =>
        DecoratedCommandLineGen(name).Select(commandLine =>
            new CommandCase(commandLine, OnAllowList: true, Kind: "allow-listed")));

    private static Gen<CommandCase> DeniedCommandGen(string[] included)
    {
        // Programs that are provably absent from the allow-list: the never-allowed pool plus the
        // allowable identities this scenario left off the list.
        var denied = NeverAllowedPool
            .Concat(AllowablePool.Except(included, StringComparer.Ordinal))
            .ToArray();

        return Gen.Elements(denied).SelectMany(name =>
            DecoratedCommandLineGen(name).Select(commandLine =>
                new CommandCase(commandLine, OnAllowList: false, Kind: "not-allow-listed")));
    }

    private static Gen<CommandCase> BlankCommandGen() =>
        Gen.Elements("", "   ", "\t", "  \t ").Select(commandLine =>
            new CommandCase(commandLine, OnAllowList: false, Kind: "unparseable"));

    /// <summary>
    /// Builds a command line whose base program canonicalizes back to <paramref name="name"/>,
    /// varying the path prefix, quoting, executable extension, and letter case.
    /// </summary>
    private static Gen<string> DecoratedCommandLineGen(string name) =>
        Gen.Elements(0, 1).SelectMany(quoted =>
        Gen.Elements(0, 1, 2).SelectMany(caseMode =>
        Gen.Elements(Exts).SelectMany(ext =>
        Gen.Elements(PathFreeArgs).SelectMany(args =>
            quoted == 0
                ? Gen.Elements(SpacelessDirs).Select(dir =>
                    Decorate(name, dir, caseMode, ext) + args)
                : Gen.Elements(SpacedDirs).SelectMany(dir =>
                    Gen.Elements('"', '\'').Select(quote =>
                        quote + Decorate(name, dir, caseMode, ext) + quote + args))))));

    private static string Decorate(string name, string dir, int caseMode, string ext) =>
        dir + ApplyCase(name, caseMode) + ext;

    private static string ApplyCase(string value, int caseMode) => caseMode switch
    {
        0 => value,
        1 => value.ToUpperInvariant(),
        _ => char.ToUpperInvariant(value[0]) + value[1..],
    };
}

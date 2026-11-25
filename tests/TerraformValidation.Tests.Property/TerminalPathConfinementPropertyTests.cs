using System.Runtime.InteropServices;
using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Infrastructure.Services;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 23: Terminal path confinement
///
/// For any path referenced by a terminal command (relative, absolute, traversal, or
/// mixed-separator), access is permitted <b>if and only if</b> the resolved path stays inside
/// the workspace directory, reusing <c>IWorkspacePathResolver.TryResolvePath</c>.
///
/// The property drives the pure decision
/// <see cref="PtySessionRegistry.AreReferencedPathsConfined"/> with a <em>real</em>
/// <see cref="WorkspacePathResolver"/> rooted at a temporary workspace directory, and checks
/// three directions at once:
/// <list type="bullet">
///   <item>
///     command lines whose arguments only reference workspace-relative paths (nested subpaths,
///     inner <c>..</c> segments that stay inside, and <c>~</c>/<c>~/sub</c> home references —
///     <c>HOME</c> is redirected to the workspace by the sandbox) are <b>confined</b>;
///   </item>
///   <item>
///     a single escaping argument (absolute path outside the workspace, <c>../</c> /
///     <c>..\</c> parent traversal, nested <c>a/../../b</c>, or a mixed-separator escape) makes
///     the whole command line <b>denied</b>, and <see cref="TerminalCommandGate.Evaluate"/>
///     reports <c>Allowed == false</c> with a client-facing reason (Requirement 20.4);
///   </item>
///   <item>
///     bare flags and separator-free barewords are not paths and never cause a denial.
///   </item>
/// </list>
/// Each generated token is also checked in isolation against both the decision function and the
/// resolver, so the verdict tracks <c>TryResolvePath</c> exactly rather than a coincidence of
/// token ordering. Tokens are randomly quoted to exercise the command-line tokenizer.
///
/// Validates: Requirements 20.3, 20.4
/// </summary>
public class TerminalPathConfinementPropertyTests
{
    private static readonly bool IsWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>The real (existing) temp directory the session is confined to.</summary>
    private static readonly string WorkspaceDirectory = CreateWorkspaceDirectory();

    /// <summary>The file-system root of the workspace drive/volume, used to build outside-absolute paths.</summary>
    private static readonly string OutsideRoot = Path.GetPathRoot(WorkspaceDirectory)!;

    /// <summary>The workspace's parent, used to build sibling paths that share a prefix but are outside.</summary>
    private static readonly string ParentDirectory = Path.GetDirectoryName(WorkspaceDirectory)!;

    private static readonly WorkspacePathResolver Resolver = new();

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 23")]
    public FsCheck.Property ReferencedPathsAreConfinedIffTheyResolveInsideTheWorkspace()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var gate = new TerminalCommandGate(allowList: null, WorkspaceDirectory, Resolver);

            // ---- Direction 1: flags and barewords are not paths, so they never deny. ----
            var noiseLine = BuildCommandLine(scenario.Program, scenario.NoiseTokens);
            Assert.True(
                PtySessionRegistry.AreReferencedPathsConfined(WorkspaceDirectory, Resolver, noiseLine),
                $"flags/barewords must not be treated as paths: '{noiseLine}'");
            Assert.True(gate.Evaluate(noiseLine).Allowed, $"gate denied a path-free command: '{noiseLine}'");

            // ---- Direction 2: workspace-relative references are confined. ----
            foreach (var confined in scenario.ConfinedPaths)
            {
                var single = BuildCommandLine(scenario.Program, new List<string> { confined });
                Assert.True(
                    PtySessionRegistry.AreReferencedPathsConfined(WorkspaceDirectory, Resolver, single),
                    $"workspace-relative path was denied: '{single}'");

                AssertResolverAgrees(confined, expectedConfined: true);
            }

            var allowedArgs = Shuffle(scenario.NoiseTokens.Concat(scenario.ConfinedPaths), scenario.Seed);
            var allowedLine = BuildCommandLine(scenario.Program, allowedArgs);
            Assert.True(
                PtySessionRegistry.AreReferencedPathsConfined(WorkspaceDirectory, Resolver, allowedLine),
                $"command referencing only workspace paths was denied: '{allowedLine}'");
            Assert.True(gate.Evaluate(allowedLine).Allowed, $"gate denied a confined command: '{allowedLine}'");

            // ---- Direction 3: any escaping reference denies (Requirement 20.4). ----
            foreach (var escaping in scenario.EscapingPaths)
            {
                var single = BuildCommandLine(scenario.Program, new List<string> { escaping });
                Assert.False(
                    PtySessionRegistry.AreReferencedPathsConfined(WorkspaceDirectory, Resolver, single),
                    $"escaping path was permitted: '{single}'");

                AssertResolverAgrees(escaping, expectedConfined: false);
            }

            var deniedArgs = Shuffle(
                scenario.NoiseTokens.Concat(scenario.ConfinedPaths).Concat(scenario.EscapingPaths),
                scenario.Seed);
            var deniedLine = BuildCommandLine(scenario.Program, deniedArgs);
            Assert.False(
                PtySessionRegistry.AreReferencedPathsConfined(WorkspaceDirectory, Resolver, deniedLine),
                $"command referencing an out-of-workspace path was permitted: '{deniedLine}'");

            var (allowed, reason) = gate.Evaluate(deniedLine);
            Assert.False(allowed, $"gate permitted an escaping command: '{deniedLine}'");
            Assert.False(string.IsNullOrWhiteSpace(reason), "denial must carry a client-facing reason");
            Assert.Contains("workspace", reason, StringComparison.OrdinalIgnoreCase);

            return true.ToProperty().Label(
                $"confined={scenario.ConfinedPaths.Count}, escaping={scenario.EscapingPaths.Count}, " +
                $"noise={scenario.NoiseTokens.Count}");
        });
    }

    /// <summary>
    /// Confirms the decision function's verdict matches the resolver it delegates to: a confined
    /// token resolves to an absolute path inside the workspace; an escaping token does not resolve
    /// at all. Home (<c>~</c>) references are normalized by the (private) sandbox rule, so they are
    /// covered through the decision function only.
    /// </summary>
    private static void AssertResolverAgrees(string token, bool expectedConfined)
    {
        var raw = Unquote(token);
        if (raw.StartsWith('~'))
        {
            return;
        }

        var resolved = Resolver.TryResolvePath(WorkspaceDirectory, raw, out var absolutePath, allowWorkspaceRoot: true);
        Assert.Equal(expectedConfined, resolved);

        if (expectedConfined)
        {
            Assert.StartsWith(WorkspaceDirectory, absolutePath, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(string.Empty, absolutePath);
        }
    }

    private static string BuildCommandLine(string program, IEnumerable<string> arguments)
        => string.Join(' ', new[] { program }.Concat(arguments));

    private static List<string> Shuffle(IEnumerable<string> tokens, int seed)
    {
        var list = tokens.ToList();
        var random = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    private static string Unquote(string token)
        => token.Length >= 2 && (token[0] == '"' || token[0] == '\'') && token[^1] == token[0]
            ? token[1..^1]
            : token;

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private sealed record Scenario(
        string Program,
        List<string> NoiseTokens,
        List<string> ConfinedPaths,
        List<string> EscapingPaths,
        int Seed);

    private static Gen<Scenario> ScenarioGen() =>
        ProgramGen().SelectMany(program =>
            Gen.Choose(0, 4).SelectMany(noiseCount =>
                Gen.ListOf(NoiseTokenGen(), noiseCount).SelectMany(noise =>
                    Gen.Choose(1, 3).SelectMany(confinedCount =>
                        Gen.ListOf(MaybeQuoted(ConfinedPathGen()), confinedCount).SelectMany(confined =>
                            Gen.Choose(1, 3).SelectMany(escapingCount =>
                                Gen.ListOf(MaybeQuoted(EscapingPathGen()), escapingCount).SelectMany(escaping =>
                                    Gen.Choose(1, 100_000).Select(seed => new Scenario(
                                        program,
                                        noise.ToList(),
                                        confined.ToList(),
                                        escaping.ToList(),
                                        seed)))))))));

    private static Gen<string> ProgramGen() =>
        Gen.Elements("cat", "ls", "grep", "cp", "terraform", "tf", "head", "wc");

    /// <summary>Flags and separator-free barewords: never path-like, so never a denial.</summary>
    private static Gen<string> NoiseTokenGen() =>
        Gen.Elements(
            "-r", "-f", "-v", "-n", "--recursive", "--json", "--no-color",
            "init", "plan", "apply", "validate", "main.tf", "variables.tf", "README");

    private static Gen<string> ConfinedPathGen() =>
        Gen.Choose(1, 3).SelectMany(depth =>
            Gen.ListOf(SegmentGen(), depth).SelectMany(segments =>
                FileNameGen().SelectMany(file =>
                    Gen.Choose(0, 6).Select(shape => BuildConfinedPath(segments.ToList(), file, shape)))));

    private static string BuildConfinedPath(List<string> segments, string file, int shape)
    {
        var forward = string.Join('/', segments.Append(file));

        return shape switch
        {
            // Plain nested workspace-relative path.
            0 => forward,
            // Explicit current-directory prefix.
            1 => "./" + forward,
            // Native-separator path (mixed-separator forms are Windows-only).
            2 => IsWindows ? string.Join('\\', segments.Append(file)) : forward,
            // Mixed separators that still stay inside the workspace.
            3 => IsWindows ? string.Join('/', segments) + "\\" + file : forward,
            // '~' denotes the workspace root because HOME is redirected there.
            4 => "~",
            // '~/sub' denotes a path beneath the workspace root.
            5 => "~/" + forward,
            // An inner '..' that cancels a segment and therefore stays inside.
            _ => string.Join('/', segments) + "/" + segments[0] + "/../" + file,
        };
    }

    private static Gen<string> EscapingPathGen() =>
        SegmentGen().SelectMany(first =>
            SegmentGen().SelectMany(second =>
                FileNameGen().SelectMany(file =>
                    Gen.Elements(EscapeVariants(first, second, file)))));

    /// <summary>
    /// Out-of-workspace references: parent traversal, nested traversal, home-relative traversal,
    /// absolute paths outside the workspace, and (on Windows, where <c>\</c> is a separator)
    /// backslash and mixed-separator escapes.
    /// </summary>
    private static IEnumerable<string> EscapeVariants(string first, string second, string file)
    {
        var variants = new List<string>
        {
            "../" + file,
            "../../" + first + "/" + file,
            first + "/../../" + file,
            first + "/" + second + "/../../../" + file,
            "~/../" + file,
            Path.Combine(OutsideRoot, "etc", file),
            Path.Combine(ParentDirectory, "sibling-" + first, file),
        };

        if (IsWindows)
        {
            variants.Add("..\\" + file);
            variants.Add(first + "\\..\\..\\" + file);
            variants.Add(first + "/..\\../" + file);
            variants.Add("~\\..\\" + file);
        }

        return variants;
    }

    /// <summary>
    /// Directory segment names. The <c>d</c> prefix keeps generated names clear of Windows DOS
    /// device names (<c>con</c>, <c>nul</c>, ...), which resolve outside any directory.
    /// </summary>
    private static Gen<string> SegmentGen() =>
        Gen.Choose(1, 6).SelectMany(length =>
            Gen.ListOf(AlphanumericGen(), length).Select(chars => "d" + new string(chars.ToArray())));

    private static Gen<string> FileNameGen() =>
        Gen.Choose(1, 6).SelectMany(length =>
            Gen.ListOf(AlphanumericGen(), length).Select(chars => "f" + new string(chars.ToArray()) + ".tf"));

    private static Gen<char> AlphanumericGen() =>
        Gen.Elements("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_".ToCharArray());

    /// <summary>Randomly wraps a token in double or single quotes to exercise the tokenizer.</summary>
    private static Gen<string> MaybeQuoted(Gen<string> inner) =>
        inner.SelectMany(token =>
            Gen.Choose(0, 2).Select(style => style switch
            {
                1 => "\"" + token + "\"",
                2 => "'" + token + "'",
                _ => token,
            }));

    private static string CreateWorkspaceDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "term-path-confine-prop",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.GetFullPath(directory);
    }
}

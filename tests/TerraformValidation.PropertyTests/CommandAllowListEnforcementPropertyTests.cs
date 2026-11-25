using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 7: Command Allow-List Enforcement
///
/// For any configured allow-list and any submitted command, the backend permits execution
/// iff the command's base program is a member of the allow-list. Commands whose base program
/// is not on the list are rejected, and a null/empty allow-list means no restriction (permit all).
///
/// Component under test: <see cref="PtySessionRegistry.IsCommandAllowed"/>.
///
/// The property builds command lines and allow-list entries from a shared pool of program
/// identities, decorating each with directory prefixes, quoted leading paths, executable
/// extensions (any case), argument suffixes, and case variations. Because every decoration is
/// designed to canonicalize back to its source program identity, the expected verdict can be
/// computed by an independent oracle (simple set membership over the canonical identities)
/// rather than by re-running the production canonicalization logic:
///   - null / empty allow-list  => always permitted;
///   - otherwise permitted iff the command's canonical base program is one of the (non-blank)
///     canonical allow-list identities; empty/unparseable command lines are rejected.
///
/// Validates: Requirements 4.6
/// </summary>
public class CommandAllowListEnforcementPropertyTests
{
    // Distinct, simple program identities (already canonical: lowercase, no directory, no
    // executable extension). Every decorated form built below canonicalizes back to one of these.
    private static readonly string[] Pool =
        { "terraform", "git", "ls", "bash", "python", "node", "curl", "docker", "kubectl", "rm" };

    // Directory prefixes safe for an UNQUOTED command token (no embedded whitespace, so the base
    // program token is not split early by ExtractBaseProgram). All either empty or end in a separator.
    private static readonly string[] SpacelessDirs =
        { "", "bin/", "/usr/bin/", "./", "..\\tools\\", "sub\\dir\\" };

    // Directory prefixes usable for quoted command tokens and for allow-list entries (which are
    // canonicalized directly, never token-parsed), including ones containing spaces.
    private static readonly string[] SpacedDirs =
        { "", "bin/", "/usr/bin/", "./", "..\\tools\\", "C:\\Program Files\\bin\\", "my dir/nested/" };

    // Recognized executable extensions (mixed case included). Only recognized extensions are used so
    // that canonicalization deterministically strips them back to the bare program identity.
    private static readonly string[] Exts =
        { "", ".exe", ".bat", ".cmd", ".com", ".EXE", ".Cmd" };

    private sealed record CommandCase(string CommandLine, string? Canonical);

    private sealed record TestCase(IReadOnlyList<string>? AllowList, string CommandLine, bool Expected);

    private static string ApplyCase(string s, int mode) => mode switch
    {
        0 => s,                                        // as-is (lowercase pool form)
        1 => s.ToUpperInvariant(),                     // upper
        _ => char.ToUpperInvariant(s[0]) + s[1..],     // title-ish
    };

    // A decorated program string that canonicalizes back to <paramref name="name"/>:
    // directory prefix + case-varied name + (optional recognized) extension.
    private static string Decorate(string name, string dir, int caseMode, string ext) =>
        dir + ApplyCase(name, caseMode) + ext;

    // Unquoted command: token + optional whitespace-led argument suffix. The base program is the
    // token (extraction breaks at the first whitespace), which canonicalizes to the pool name.
    private static Gen<CommandCase> UnquotedCommandGen() =>
        Gen.Elements(Pool).SelectMany(name =>
        Gen.Elements(SpacelessDirs).SelectMany(dir =>
        Gen.Elements(0, 1, 2).SelectMany(caseMode =>
        Gen.Elements(Exts).SelectMany(ext =>
        Gen.Elements("", " plan", " -v x", "   ", " apply --auto-approve").Select(args =>
            new CommandCase(Decorate(name, dir, caseMode, ext) + args, name))))));

    // Quoted command: a leading quoted path (may contain spaces) + optional argument suffix. The
    // quoted contents are the base program and canonicalize to the pool name.
    private static Gen<CommandCase> QuotedCommandGen() =>
        Gen.Elements(Pool).SelectMany(name =>
        Gen.Elements(SpacedDirs).SelectMany(dir =>
        Gen.Elements(0, 1, 2).SelectMany(caseMode =>
        Gen.Elements(Exts).SelectMany(ext =>
        Gen.Elements('"', '\'').SelectMany(quote =>
        Gen.Elements("", " plan", " -c").Select(args =>
            new CommandCase(quote + Decorate(name, dir, caseMode, ext) + quote + args, name)))))));

    // Empty / whitespace-only command line: no recognizable base program.
    private static Gen<CommandCase> EmptyCommandGen() =>
        Gen.Elements("", "   ", "\t", "  \t ").Select(s => new CommandCase(s, (string?)null));

    private static Gen<CommandCase> CommandGen() =>
        Gen.OneOf(UnquotedCommandGen(), QuotedCommandGen(), EmptyCommandGen());

    // Generates an allow-list state: either null (no restriction), or a list assembled from a
    // random subset of the pool (each entry decorated) plus optional blank entries that the code
    // must skip. Returns the actual list passed to the SUT alongside the canonical identities the
    // oracle considers "present".
    private static Gen<(IReadOnlyList<string>? AllowList, HashSet<string> AllowSet)> AllowListGen() =>
        Gen.ListOf(Gen.Elements(true, false), Pool.Length).SelectMany(bits =>
        Gen.Elements(SpacedDirs).SelectMany(dir =>
        Gen.Elements(0, 1, 2).SelectMany(caseMode =>
        Gen.Elements(Exts).SelectMany(ext =>
        Gen.Choose(0, 2).SelectMany(blankCount =>
        Gen.Elements(0, 1).Select(mode =>
        {
            var included = Pool.Where((_, i) => bits[i]).ToArray();

            var entries = included
                .Select(n => Decorate(n, dir, caseMode, ext))
                .ToList();
            for (var i = 0; i < blankCount; i++)
            {
                entries.Add(i % 2 == 0 ? string.Empty : "   ");
            }

            IReadOnlyList<string>? allowList = mode == 0 ? null : entries;
            var allowSet = new HashSet<string>(included, StringComparer.Ordinal);
            return (allowList, allowSet);
        }))))));

    private static Gen<TestCase> CaseGen() =>
        AllowListGen().SelectMany(a =>
        CommandGen().Select(cmd =>
        {
            var (allowList, allowSet) = a;

            // Independent oracle: no allow-list => permit all; otherwise permit iff the command's
            // canonical base program is one of the non-blank canonical allow-list identities.
            var expected = (allowList is null || allowList.Count == 0)
                ? true
                : cmd.Canonical is not null && allowSet.Contains(cmd.Canonical);

            return new TestCase(allowList, cmd.CommandLine, expected);
        }));

    [Property(MaxTest = 300)]
    public Property CommandIsPermittedIffBaseProgramIsOnTheAllowList()
    {
        return Prop.ForAll(Arb.From(CaseGen()), tc =>
        {
            var actual = PtySessionRegistry.IsCommandAllowed(tc.AllowList, tc.CommandLine);
            return actual == tc.Expected;
        });
    }

    // ---- Focused examples pinning the boundary behaviors described by Requirement 4.6 ----

    [Fact]
    public void NullAllowListPermitsAnyCommand()
    {
        Assert.True(PtySessionRegistry.IsCommandAllowed(null, "rm -rf /"));
        Assert.True(PtySessionRegistry.IsCommandAllowed(null, ""));
    }

    [Fact]
    public void EmptyAllowListPermitsAnyCommand()
    {
        Assert.True(PtySessionRegistry.IsCommandAllowed(Array.Empty<string>(), "anything --here"));
    }

    [Fact]
    public void CommandOnAllowListIsPermittedIgnoringPathAndExtension()
    {
        var allow = new[] { "terraform", "git" };
        Assert.True(PtySessionRegistry.IsCommandAllowed(allow, "/usr/local/bin/terraform plan"));
        Assert.True(PtySessionRegistry.IsCommandAllowed(allow, "\"C:\\Program Files\\bin\\Terraform.EXE\" apply"));
    }

    [Fact]
    public void CommandNotOnAllowListIsRejected()
    {
        var allow = new[] { "terraform", "git" };
        Assert.False(PtySessionRegistry.IsCommandAllowed(allow, "rm -rf /"));
        Assert.False(PtySessionRegistry.IsCommandAllowed(allow, ""));
    }
}

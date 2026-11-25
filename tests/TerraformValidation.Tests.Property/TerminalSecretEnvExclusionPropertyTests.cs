using System.Runtime.InteropServices;
using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 21: Terminal secret-env exclusion
///
/// For any parent process environment, the child environment handed to a spawned terminal
/// process contains only keys from the pass-through allow-list (plus the explicit
/// <c>TERM</c>/<c>HOME</c>/<c>TMP</c> redirections) and contains none of the platform secret
/// environment variables.
///
/// The generator seeds the <em>real</em> parent process environment with realistic platform
/// secret names (connection strings, cloud credentials, provider API keys, Sentry DSN, cache
/// and database passwords) as well as arbitrary random names, then asks
/// <see cref="PortaPtySession.BuildMinimalEnvironment"/> for the child environment. Because the
/// builder works from an allow-list, every seeded name must be absent — secrets are excluded by
/// construction, not by filtering. Each secret-shaped name is additionally asserted to be
/// recognized by <see cref="PortaPtySession.IsDeniedSecretEnv"/>, which is the auditable denial
/// that guards against a future edit adding a secret-bearing variable to the allow-list.
///
/// Validates: Requirements 20.1
/// </summary>
public class TerminalSecretEnvExclusionPropertyTests
{
    private static readonly bool IsWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>
    /// Names the builder is allowed to emit: the documented pass-through allow-list plus the
    /// explicitly set redirections. Compared case-insensitively on Windows, where the process
    /// environment itself is case-insensitive.
    /// </summary>
    private static readonly HashSet<string> AllowedChildEnvNames =
        new(PortaPtySession.PassthroughEnvNames(IsWindows)
                .Concat(PortaPtySession.RedirectedEnvNames(IsWindows)),
            IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 21")]
    public FsCheck.Property ChildEnvironmentExcludesPlatformSecrets_AndCarriesOnlyAllowlistedNames()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var (secretNames, randomNames) = scenario;

            // Every realistic platform secret name is recognized by the auditable denial set.
            foreach (var secret in secretNames)
            {
                Assert.True(
                    PortaPtySession.IsDeniedSecretEnv(secret),
                    $"expected '{secret}' to be denied as a platform secret");
            }

            var seeded = secretNames
                .Concat(randomNames)
                .Where(IsSettableName)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var workspaceDir = Path.Combine(Path.GetTempPath(), "pty-secret-env-prop", Guid.NewGuid().ToString("N"));
            var saved = seeded.ToDictionary(
                name => name,
                Environment.GetEnvironmentVariable,
                StringComparer.Ordinal);

            IDictionary<string, string> childEnv;
            try
            {
                // Seed the real parent environment, so the child environment is built while the
                // secrets are genuinely present and inheritable.
                foreach (var name in seeded)
                {
                    Environment.SetEnvironmentVariable(name, "seeded-parent-value");
                }

                childEnv = PortaPtySession.BuildMinimalEnvironment(workspaceDir);
            }
            finally
            {
                foreach (var (name, value) in saved)
                {
                    Environment.SetEnvironmentVariable(name, value);
                }
            }

            foreach (var key in childEnv.Keys)
            {
                // No secret-bearing name ever reaches the child.
                Assert.False(
                    PortaPtySession.IsDeniedSecretEnv(key),
                    $"child environment leaked secret-bearing variable '{key}'");

                // Only allow-listed / explicitly redirected names are present.
                Assert.True(
                    AllowedChildEnvNames.Contains(key),
                    $"child environment carried non-allowlisted variable '{key}'");
            }

            // Nothing seeded into the parent environment (secret or arbitrary) is inherited.
            foreach (var name in seeded)
            {
                Assert.False(
                    childEnv.ContainsKey(name),
                    $"child environment inherited parent variable '{name}'");
            }

            // The sandbox redirections are always applied, so HOME/TMP point at the workspace
            // rather than at host directories.
            foreach (var redirected in PortaPtySession.RedirectedEnvNames(IsWindows))
            {
                Assert.True(
                    childEnv.ContainsKey(redirected),
                    $"child environment missing redirection '{redirected}'");
            }

            Assert.Equal("xterm-256color", childEnv["TERM"]);
            Assert.Equal(workspaceDir, childEnv[IsWindows ? "USERPROFILE" : "HOME"]);

            return true.ToProperty().Label(
                $"secrets={secretNames.Count}, random={randomNames.Count}, childKeys={childEnv.Count}");
        });
    }

    /// <summary>
    /// Names that can actually be written to the process environment and that do not collide
    /// with an allow-listed name (clobbering <c>PATH</c> would sabotage the host process rather
    /// than exercise the property).
    /// </summary>
    private static bool IsSettableName(string name)
        => !string.IsNullOrWhiteSpace(name)
           && !name.Contains('=', StringComparison.Ordinal)
           && !name.Contains('\0', StringComparison.Ordinal)
           && name.Length <= 200
           && !AllowedChildEnvNames.Contains(name);

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<(List<string> SecretNames, List<string> RandomNames)> ScenarioGen() =>
        Gen.Choose(1, 6).SelectMany(secretCount =>
            Gen.ListOf(SecretEnvNameGen(), secretCount).SelectMany(secrets =>
                Gen.Choose(0, 5).SelectMany(randomCount =>
                    Gen.ListOf(RandomEnvNameGen(), randomCount).Select(randoms =>
                        (secrets.ToList(), randoms.ToList())))));

    /// <summary>
    /// Realistic platform secret variable names: ASP.NET Core configuration-style names used by
    /// this platform, plus the conventional cloud/provider/database environment variables a host
    /// may export.
    /// </summary>
    private static Gen<string> SecretEnvNameGen() =>
        Gen.Elements(
            // Platform configuration bindings.
            "ConnectionStrings__PostgreSQL",
            "ConnectionStrings__Redis",
            "Ai__OpenAiApiKey",
            "Ai__AnthropicApiKey",
            "Observability__SentryDsn",
            "CostEstimation__ApiKey",
            "Secrets__KeyVaultUri",
            "Kms__MasterKeyId",
            "AuditExport__DestinationBucket",
            // Cloud / vault credentials.
            "AWS_SECRET_ACCESS_KEY",
            "AWS_SESSION_TOKEN",
            "AZURE_CLIENT_SECRET",
            "GOOGLE_APPLICATION_CREDENTIALS",
            "GCP_SERVICE_ACCOUNT_JSON",
            "VAULT_TOKEN",
            // Database / cache credentials.
            "DB_PASSWORD",
            "REDIS_PASSWORD",
            "POSTGRES_PASSWORD",
            "PGPASSWORD",
            "DATABASE_URL",
            // Miscellaneous provider secrets.
            "GITHUB_TOKEN",
            "OIDC_CLIENT_SECRET",
            "TF_VAR_private_key");

    /// <summary>
    /// Arbitrary environment variable names in the shape a host may actually export: letters,
    /// digits, underscores, and configuration-style double underscores. These may or may not look
    /// like secrets; either way the allow-list must keep them out of the child.
    /// </summary>
    private static Gen<string> RandomEnvNameGen() =>
        Gen.Choose(1, 24).SelectMany(length =>
            Gen.ListOf(NameCharGen(), length)
                .Select(chars => new string(chars.ToArray())));

    private static Gen<char> NameCharGen() =>
        Gen.Elements("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789___".ToCharArray());
}

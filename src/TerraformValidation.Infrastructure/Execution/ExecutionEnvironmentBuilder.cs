using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Process environment for one Terraform invocation, plus everything needed to clean it up and to
/// keep its secrets out of logs. Dispose deletes the per-invocation AWS config directory.
/// </summary>
public sealed class ExecutionEnvironment : IDisposable
{
    public required Dictionary<string, string> Variables { get; init; }
    public required IReadOnlyList<string> RemovedVariables { get; init; }
    public required IReadOnlyList<string> LogLines { get; init; }
    public required OutputScrubber Scrubber { get; init; }
    public required bool UsesLocalStack { get; init; }
    public required bool HasWorkspaceAwsCredentials { get; init; }
    public string? AwsConfigDirectory { get; init; }

    public void Dispose()
    {
        if (AwsConfigDirectory is not null)
        {
            try { Directory.Delete(AwsConfigDirectory, recursive: true); } catch { /* best effort */ }
        }
    }
}

/// <summary>
/// Builds the environment for Terraform processes from resolved workspace variables.
/// Replaces the per-call-site copies that shared one AWS credentials file between concurrent runs,
/// logged non-sensitive values (often AWS keys) in clear text, and left credentials on disk.
/// </summary>
public static class ExecutionEnvironmentBuilder
{
    public const string LocalStackAccessKey = "test";

    private static readonly (string EnvKey, string[] TfVars)[] AwsVariableMapping =
    {
        ("AWS_ACCESS_KEY_ID", new[] { "access_key" }),
        ("AWS_SECRET_ACCESS_KEY", new[] { "secret_key" }),
        ("AWS_DEFAULT_REGION", new[] { "account_region", "region" }),
        ("AWS_SESSION_TOKEN", new[] { "session_token" }),
    };

    /// <summary>Converts merged variables (variable sets + workspace variables) into execution variables.</summary>
    public static ExecutionVariables FromMerged(MergedVariables merged) =>
        new(merged.TerraformVariables, merged.EnvironmentVariables,
            merged.SensitiveKeys ?? new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Every sensitive value, and AWS credentials whether or not they were flagged.</summary>
    public static List<string?> SecretValues(ExecutionVariables variables)
    {
        var secrets = new List<string?>();
        foreach (var key in variables.SensitiveKeys)
        {
            if (variables.Environment.TryGetValue(key, out var v1)) secrets.Add(v1);
            if (variables.Terraform.TryGetValue(key, out var v2)) secrets.Add(v2);
        }
        foreach (var key in new[] { "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN", "AWS_ACCESS_KEY_ID" })
            if (variables.Environment.TryGetValue(key, out var v)) secrets.Add(v);
        foreach (var key in new[] { "secret_key", "access_key", "session_token" })
            if (variables.Terraform.TryGetValue(key, out var v)) secrets.Add(v);
        return secrets;
    }

    /// <summary>A scrubber for text produced with these variables, without building a process environment.</summary>
    public static OutputScrubber ScrubberFor(ExecutionVariables variables) => new(SecretValues(variables));

    public static ExecutionEnvironment Build(
        ExecutionVariables variables,
        ExecutionMode mode,
        FeatureFlagsConfig featureFlags,
        LocalStackConfig localStack,
        string invocationId)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TF_IN_AUTOMATION"] = "true",
            ["TF_INPUT"] = "0",
            ["CHECKPOINT_DISABLE"] = "1",
        };
        var logLines = new List<string>();
        var secrets = SecretValues(variables);

        foreach (var (key, value) in variables.Environment)
        {
            env[key] = value;
            logLines.Add(variables.SensitiveKeys.Contains(key) ? $"Set env {key} (sensitive)" : $"Set env {key}");
        }
        foreach (var (key, value) in variables.Terraform)
        {
            env[$"TF_VAR_{key}"] = value;
            logLines.Add(variables.SensitiveKeys.Contains(key) ? $"Set TF_VAR_{key} (sensitive)" : $"Set TF_VAR_{key}");
        }

        var hasWorkspaceCredentials =
            env.ContainsKey("AWS_ACCESS_KEY_ID") && env.ContainsKey("AWS_SECRET_ACCESS_KEY");

        var useLocalStack = mode == ExecutionMode.LocalApply && featureFlags.EnableLocalstack;
        if (useLocalStack)
        {
            // Never send real credentials to the emulator, and make sure nothing can fall through to AWS.
            env["AWS_ACCESS_KEY_ID"] = LocalStackAccessKey;
            env["AWS_SECRET_ACCESS_KEY"] = LocalStackAccessKey;
            env.Remove("AWS_SESSION_TOKEN");
            env["AWS_DEFAULT_REGION"] = localStack.Region;
            env["AWS_REGION"] = localStack.Region;
            env["AWS_ENDPOINT_URL"] = localStack.Endpoint;
            foreach (var tfVar in new[] { "access_key", "secret_key" })
                env[$"TF_VAR_{tfVar}"] = LocalStackAccessKey;
            env.Remove("TF_VAR_session_token");
            logLines.Add($"LocalStack mode: AWS calls go to {localStack.Endpoint} with test credentials");
        }

        // Many configurations declare var.access_key / var.secret_key / var.region; fill them from the
        // AWS environment variables when the workspace did not set them explicitly.
        foreach (var (envKey, tfVars) in AwsVariableMapping)
        {
            if (!env.TryGetValue(envKey, out var envValue)) continue;
            foreach (var tfVar in tfVars)
            {
                var tfKey = $"TF_VAR_{tfVar}";
                if (env.ContainsKey(tfKey)) continue;
                env[tfKey] = envValue;
                logLines.Add($"Mapped {envKey} to {tfKey}");
            }
        }

        if (!useLocalStack)
        {
            logLines.Add(hasWorkspaceCredentials
                ? "Using the AWS credentials configured on the workspace"
                : "No AWS credentials on the workspace; only AWS_* environment variables of the server process apply");
        }

        // Isolate from the machine's ~/.aws profiles: a private config directory per invocation, so
        // concurrent runs never share (or delete) each other's credentials.
        var configDir = Path.Combine(Path.GetTempPath(), "tf-platform-aws", invocationId);
        Directory.CreateDirectory(configDir);
        var region = env.GetValueOrDefault("AWS_DEFAULT_REGION") ?? env.GetValueOrDefault("AWS_REGION") ?? "us-east-1";
        File.WriteAllText(Path.Combine(configDir, "config"), $"[default]\nregion = {region}\n");
        var credentials = string.Empty;
        if (env.TryGetValue("AWS_ACCESS_KEY_ID", out var accessKey) && env.TryGetValue("AWS_SECRET_ACCESS_KEY", out var secretKey))
        {
            credentials = $"[default]\naws_access_key_id = {accessKey}\naws_secret_access_key = {secretKey}\n";
            if (env.TryGetValue("AWS_SESSION_TOKEN", out var token))
                credentials += $"aws_session_token = {token}\n";
        }
        File.WriteAllText(Path.Combine(configDir, "credentials"), credentials);
        env["AWS_CONFIG_FILE"] = Path.Combine(configDir, "config");
        env["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(configDir, "credentials");

        return new ExecutionEnvironment
        {
            Variables = env,
            RemovedVariables = new[] { "AWS_PROFILE", "AWS_DEFAULT_PROFILE" },
            LogLines = logLines,
            Scrubber = new OutputScrubber(secrets),
            UsesLocalStack = useLocalStack,
            HasWorkspaceAwsCredentials = hasWorkspaceCredentials,
            AwsConfigDirectory = configDir,
        };
    }
}

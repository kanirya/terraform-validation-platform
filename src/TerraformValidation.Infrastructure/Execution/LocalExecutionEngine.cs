using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Runs Terraform directly on the host machine (no Docker).
/// Loads workspace variables (AWS creds, TF vars) from the database and injects them.
/// </summary>
public class LocalExecutionEngine : IExecutionEngine
{
    private readonly ILogger<LocalExecutionEngine> _logger;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly LocalStackConfig _localStackConfig;
    private readonly PlatformDbContext _db;

    public LocalExecutionEngine(
        ILogger<LocalExecutionEngine> logger,
        IOptions<FeatureFlagsConfig> featureFlags,
        IOptions<LocalStackConfig> localStackConfig,
        PlatformDbContext db)
    {
        _logger = logger;
        _featureFlags = featureFlags.Value;
        _localStackConfig = localStackConfig.Value;
        _db = db;
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var logs = new List<ExecutionLogEntry>();
        var overridePath = Path.Combine(request.SourceDir, "_platform_override.tf");
        var overrideCreated = false;
        string? cloudBlockFile = null;
        string? cloudBlockOriginal = null;

        try
        {
            // Validate source directory
            if (!Directory.Exists(request.SourceDir))
            {
                return FailResult(request, logs, stopwatch, "SOURCE_DIR_NOT_FOUND",
                    $"Terraform directory not found: {request.SourceDir}", "validation");
            }

            // Workspace isolation: copy terraform files to a workspace-specific directory
            // so each workspace has its own .terraform state and tfplan
            var workingDir = request.SourceDir;
            if (request.WorkspaceId.HasValue)
            {
                var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", request.WorkspaceId.Value.ToString());
                Directory.CreateDirectory(isolatedDir);

                // Copy all .tf, .tfvars, .tfvars.json files (not .terraform or tfplan)
                foreach (var file in Directory.GetFiles(request.SourceDir))
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith(".") || name == "tfplan" || name == "tfrefresh") continue;
                    File.Copy(file, Path.Combine(isolatedDir, name), overwrite: true);
                }

                // Also ensure the latest state file from the isolated dir is preserved
                // (it may have been updated by a previous apply)
                var isolatedState = Path.Combine(isolatedDir, "terraform.tfstate");
                var sourceState = Path.Combine(request.SourceDir, "terraform.tfstate");
                if (File.Exists(isolatedState) && File.Exists(sourceState))
                {
                    // Use whichever is newer
                    var isolatedTime = File.GetLastWriteTimeUtc(isolatedState);
                    var sourceTime = File.GetLastWriteTimeUtc(sourceState);
                    if (sourceTime > isolatedTime)
                        File.Copy(sourceState, isolatedState, overwrite: true);
                    // else keep the isolated one (it's newer from a previous apply)
                }
                // Copy subdirectories (modules, etc.) but not .terraform
                foreach (var dir in Directory.GetDirectories(request.SourceDir))
                {
                    var dirName = Path.GetFileName(dir);
                    if (dirName == ".terraform" || dirName.StartsWith(".")) continue;
                    CopyDirectory(dir, Path.Combine(isolatedDir, dirName));
                }

                workingDir = isolatedDir;
                Log(logs, "init", request.CorrelationId, $"Using isolated workspace dir: {isolatedDir}");
            }

            overridePath = Path.Combine(workingDir, "_platform_override.tf");

            // Build environment variables — start with defaults
            var envVars = new Dictionary<string, string>
            {
                ["TF_IN_AUTOMATION"] = "true",
                // Bypass any cloud/remote backend
                ["TF_CLI_ARGS_init"] = "-backend=false",
            };

            // Load workspace variables from database (AWS creds, TF vars, etc.)
            try
            {
                // If WorkspaceId is provided, use it directly; otherwise fall back to path matching
                Domain.Entities.WorkspaceEntity? workspace = null;

                if (request.WorkspaceId.HasValue)
                {
                    workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == request.WorkspaceId.Value, ct);
                    Log(logs, "init", request.CorrelationId, workspace is not null
                        ? $"Found workspace by ID: {workspace.Name} (ID: {workspace.Id})"
                        : $"No workspace found with ID: {request.WorkspaceId}");
                }

                if (workspace is null)
                {
                    // Fall back to path matching — prefer workspace that has variables
                    var matchingWorkspaces = await _db.Workspaces
                        .Where(w => w.TerraformDirectoryPath == request.SourceDir)
                        .ToListAsync(ct);

                    if (matchingWorkspaces.Count > 1)
                    {
                        // Multiple workspaces with same path — pick the one that has variables
                        foreach (var ws in matchingWorkspaces)
                        {
                            var hasVars = await _db.WorkspaceVariables.AnyAsync(v => v.WorkspaceId == ws.Id, ct);
                            if (hasVars) { workspace = ws; break; }
                        }
                        workspace ??= matchingWorkspaces.First();
                        Log(logs, "init", request.CorrelationId,
                            $"Multiple workspaces match path, selected: {workspace.Name} (ID: {workspace.Id})");
                    }
                    else
                    {
                        workspace = matchingWorkspaces.FirstOrDefault();
                    }

                    Log(logs, "init", request.CorrelationId, workspace is not null
                        ? $"Found workspace by path: {workspace.Name} (ID: {workspace.Id})"
                        : $"No workspace found matching path: {request.SourceDir}");
                }

                if (workspace is not null)
                {
                    var variables = await _db.WorkspaceVariables
                        .Where(v => v.WorkspaceId == workspace.Id)
                        .ToListAsync(ct);

                    foreach (var v in variables)
                    {
                        if (v.Category == "environment")
                        {
                            envVars[v.Key] = v.Value;
                            Log(logs, "init", request.CorrelationId,
                                v.Sensitive ? $"Set env: {v.Key}=***" : $"Set env: {v.Key}={v.Value}");
                        }
                        else if (v.Category == "terraform")
                        {
                            envVars[$"TF_VAR_{v.Key}"] = v.Value;
                            Log(logs, "init", request.CorrelationId,
                                v.Sensitive ? $"Set TF_VAR_{v.Key}=***" : $"Set TF_VAR_{v.Key}={v.Value}");
                        }
                    }

                    // Auto-map AWS env vars → TF_VAR_ equivalents for common Terraform provider patterns
                    // Many Terraform configs use var.access_key / var.secret_key / var.account_region
                    var awsMapping = new Dictionary<string, string[]>
                    {
                        ["AWS_ACCESS_KEY_ID"] = new[] { "access_key" },
                        ["AWS_SECRET_ACCESS_KEY"] = new[] { "secret_key" },
                        ["AWS_DEFAULT_REGION"] = new[] { "account_region", "region" },
                        ["AWS_SESSION_TOKEN"] = new[] { "session_token" },
                    };

                    foreach (var (envKey, tfVarNames) in awsMapping)
                    {
                        if (envVars.TryGetValue(envKey, out var envValue))
                        {
                            foreach (var tfVar in tfVarNames)
                            {
                                var tfKey = $"TF_VAR_{tfVar}";
                                if (!envVars.ContainsKey(tfKey))
                                {
                                    envVars[tfKey] = envValue;
                                    Log(logs, "init", request.CorrelationId,
                                        $"Auto-mapped {envKey} → {tfKey}");
                                }
                            }
                        }
                    }

                    if (variables.Count > 0)
                        Log(logs, "init", request.CorrelationId, $"Loaded {variables.Count} workspace variable(s)");
                    else
                        Log(logs, "init", request.CorrelationId, "⚠ No workspace variables set — add AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY, AWS_DEFAULT_REGION in the Variables tab", "Warning");
                }
            }
            catch (Exception dbEx)
            {
                Log(logs, "init", request.CorrelationId, $"Failed to load workspace variables: {dbEx.Message}", "Warning");
            }

            // Handle cloud {} block — temporarily remove it for local execution
            var tfFiles = Directory.GetFiles(workingDir, "*.tf");

            foreach (var tf in tfFiles)
            {
                try
                {
                    var content = File.ReadAllText(tf);
                    if (content.Contains("cloud {"))
                    {
                        cloudBlockFile = tf;
                        cloudBlockOriginal = content;

                        // Remove the entire cloud { ... } block (handles nested braces)
                        var modified = RemoveCloudBlock(content);
                        File.WriteAllText(tf, modified);
                        Log(logs, "init", request.CorrelationId,
                            $"Temporarily removed cloud {{}} block from {Path.GetFileName(tf)} for local execution");
                        break;
                    }
                }
                catch { }
            }

            // Only override AWS config for LocalStack mode
            if (request.Mode == ExecutionMode.LocalApply && _featureFlags.EnableLocalstack)
            {
                envVars["AWS_ACCESS_KEY_ID"] = "test";
                envVars["AWS_SECRET_ACCESS_KEY"] = "test";
                envVars["AWS_DEFAULT_REGION"] = _localStackConfig.Region;
                envVars["AWS_ENDPOINT_URL"] = _localStackConfig.Endpoint;
                Log(logs, "init", request.CorrelationId, "Using LocalStack mode");
            }
            else
            {
                Log(logs, "init", request.CorrelationId, "Using real AWS credentials from machine");
            }

            // Build command stages
            var stages = new List<(string Stage, string Command)>
            {
                ("init", "terraform init -no-color -input=false"),
                ("validate", "terraform validate -no-color"),
            };

            // Optional: refresh state from live AWS before planning
            if (request.RefreshFirst)
            {
                stages.Add(("refresh", "terraform refresh -no-color -input=false"));
            }

            // Plan command with optional -var-file (validated against injection)
            var planCmd = "terraform plan -out=tfplan -no-color -input=false";
            if (request.TfvarsFilePath is not null)
            {
                // Strict validation: only allow safe path characters to prevent command injection
                if (!System.Text.RegularExpressions.Regex.IsMatch(request.TfvarsFilePath, @"^[\w\-./\\]+$"))
                    throw new InvalidOperationException("TfvarsFilePath contains invalid characters");
                planCmd = $"terraform plan -var-file=\"{request.TfvarsFilePath}\" -out=tfplan -no-color -input=false";
            }
            stages.Add(("plan", planCmd));
            stages.Add(("show", "terraform show -json tfplan"));

            string? planShowJson = null;

            foreach (var (stage, command) in stages)
            {
                Log(logs, stage, request.CorrelationId, $"$ {command}");

                var result = await RunProcessAsync(command, workingDir, envVars, request.TimeoutMs, ct);

                // Always log stdout and stderr
                if (!string.IsNullOrWhiteSpace(result.Stdout))
                    Log(logs, stage, request.CorrelationId, result.Stdout);
                if (!string.IsNullOrWhiteSpace(result.Stderr))
                    Log(logs, stage, request.CorrelationId, result.Stderr, "Warning");

                if (result.ExitCode != 0)
                {
                    Log(logs, stage, request.CorrelationId, $"Exit code: {result.ExitCode}", "Error");
                    stopwatch.Stop();
                    CleanupOverride(overridePath, overrideCreated); RestoreCloudBlock(cloudBlockFile, cloudBlockOriginal);
                    return new ExecutionResult(
                        RunId: request.RunId,
                        Status: ExecutionStatus.Failed,
                        PlanArtifact: null,
                        Logs: logs,
                        Error: new ExecutionError("CLI_ERROR",
                            result.Stderr.Length > 0 ? result.Stderr.Trim() : result.Stdout.Trim(),
                            stage, null),
                        DurationMs: (int)stopwatch.ElapsedMilliseconds,
                        TerraformVersion: "local",
                        ProviderVersions: new Dictionary<string, string>());
                }

                Log(logs, stage, request.CorrelationId, $"✓ {stage} completed ({result.DurationMs}ms)");

                if (stage == "show")
                    planShowJson = result.Stdout;
            }

            // Parse plan artifact
            PlanArtifactData? planArtifact = null;
            if (planShowJson is not null)
            {
                try
                {
                    using var doc = JsonDocument.Parse(planShowJson);
                    planArtifact = new PlanArtifactData(
                        ArtifactId: Guid.NewGuid(),
                        StorageBackend: "postgres",
                        S3Key: null, S3Bucket: null,
                        SizeBytes: System.Text.Encoding.UTF8.GetByteCount(planShowJson));
                }
                catch (JsonException ex)
                {
                    Log(logs, "show", request.CorrelationId, $"Failed to parse plan JSON: {ex.Message}", "Warning");
                }
            }

            stopwatch.Stop();
            Log(logs, "complete", request.CorrelationId, $"✓ Execution completed in {stopwatch.ElapsedMilliseconds}ms");

            // Cleanup override file
            CleanupOverride(overridePath, overrideCreated); RestoreCloudBlock(cloudBlockFile, cloudBlockOriginal);

            return new ExecutionResult(
                RunId: request.RunId,
                Status: ExecutionStatus.Success,
                PlanArtifact: planArtifact,
                Logs: logs,
                Error: null,
                DurationMs: (int)stopwatch.ElapsedMilliseconds,
                TerraformVersion: "local",
                ProviderVersions: new Dictionary<string, string>(),
                PlanJson: planShowJson);
        }
        catch (OperationCanceledException)
        {
            CleanupOverride(overridePath, overrideCreated); RestoreCloudBlock(cloudBlockFile, cloudBlockOriginal);
            stopwatch.Stop();
            return FailResult(request, logs, stopwatch, "TIMEOUT", "Execution timed out", null);
        }
        catch (Exception ex)
        {
            CleanupOverride(overridePath, overrideCreated); RestoreCloudBlock(cloudBlockFile, cloudBlockOriginal);
            stopwatch.Stop();
            _logger.LogError(ex, "Execution failed for run {RunId}", request.RunId);
            return FailResult(request, logs, stopwatch, "INTERNAL_ERROR", ex.Message, null);
        }
    }

    private static void CleanupOverride(string path, bool created)
    {
        if (created && File.Exists(path))
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static void RestoreCloudBlock(string? file, string? original)
    {
        if (file is not null && original is not null)
        {
            try { File.WriteAllText(file, original); } catch { }
        }
    }

    /// <summary>
    /// Remove the cloud { ... } block from Terraform config, handling nested braces.
    /// </summary>
    private static string RemoveCloudBlock(string content)
    {
        var idx = content.IndexOf("cloud {");
        if (idx < 0) return content;

        // Find the start of the line containing "cloud {"
        var lineStart = content.LastIndexOf('\n', idx);
        if (lineStart < 0) lineStart = 0; else lineStart++;

        // Count braces to find the matching closing brace
        var braceCount = 0;
        var endIdx = idx;
        for (var i = idx; i < content.Length; i++)
        {
            if (content[i] == '{') braceCount++;
            else if (content[i] == '}')
            {
                braceCount--;
                if (braceCount == 0)
                {
                    endIdx = i + 1;
                    break;
                }
            }
        }

        // Skip any trailing newline
        if (endIdx < content.Length && content[endIdx] == '\r') endIdx++;
        if (endIdx < content.Length && content[endIdx] == '\n') endIdx++;

        return content[..lineStart] + content[endIdx..];
    }

    public Task CancelExecutionAsync(string runId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    private async Task<CommandResult> RunProcessAsync(
        string command, string workingDir, Dictionary<string, string> envVars,
        int timeoutMs, CancellationToken ct)
    {
        var startTime = DateTime.UtcNow;
        var parts = command.Split(' ', 2);

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = parts[0],
            Arguments = parts.Length > 1 ? parts[1] : "",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // Only set env vars we explicitly want — let the rest inherit from the machine
        foreach (var (key, value) in envVars)
            process.StartInfo.EnvironmentVariables[key] = value;

        // Force-clear AWS profile/config to prevent conflicts with explicit credentials
        // Write credentials into a temp credentials file under [default] profile
        // This avoids the "Profile was specified along with environment variables" conflict
        var emptyConfigDir = Path.Combine(Path.GetTempPath(), "tf-platform-empty-aws");
        Directory.CreateDirectory(emptyConfigDir);
        var emptyConfigFile = Path.Combine(emptyConfigDir, "config");
        var emptyCredsFile = Path.Combine(emptyConfigDir, "credentials");

        // Build the [default] profile config with region
        var region = envVars.GetValueOrDefault("AWS_DEFAULT_REGION", "us-east-1");
        File.WriteAllText(emptyConfigFile, $"[default]\nregion = {region}\n");

        // If AWS creds are in env vars, write them to the credentials file as [default] profile
        // and REMOVE them from env vars to avoid the profile+env var conflict
        var hasAccessKey = envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var accessKey);
        var hasSecretKey = envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var secretKey);
        if (hasAccessKey && hasSecretKey)
        {
            var credsContent = $"[default]\naws_access_key_id = {accessKey}\naws_secret_access_key = {secretKey}\n";
            if (envVars.TryGetValue("AWS_SESSION_TOKEN", out var sessionToken))
                credsContent += $"aws_session_token = {sessionToken}\n";
            File.WriteAllText(emptyCredsFile, credsContent);
            // Keep env vars — the clean config file prevents profile conflicts
        }
        else
        {
            File.WriteAllText(emptyCredsFile, "");
        }

        process.StartInfo.EnvironmentVariables["AWS_CONFIG_FILE"] = emptyConfigFile;
        process.StartInfo.EnvironmentVariables["AWS_SHARED_CREDENTIALS_FILE"] = emptyCredsFile;
        process.StartInfo.EnvironmentVariables.Remove("AWS_PROFILE");
        process.StartInfo.EnvironmentVariables.Remove("AWS_DEFAULT_PROFILE");

        process.Start();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        var stdoutTask = ReadLimitedAsync(process.StandardOutput, 5 * 1024 * 1024, timeoutCts.Token); // 5MB cap
        var stderrTask = ReadLimitedAsync(process.StandardError, 1 * 1024 * 1024, timeoutCts.Token); // 1MB cap

        try
        {
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            return new CommandResult(process.ExitCode, stdout, stderr,
                (int)(DateTime.UtcNow - startTime).TotalMilliseconds);
        }
        finally
        {
            // Clean up credential temp files
            try { File.Delete(emptyCredsFile); } catch { }
            try { File.Delete(emptyConfigFile); } catch { }
        }
    }

    private static async Task<string> ReadLimitedAsync(System.IO.StreamReader reader, int maxBytes, CancellationToken ct)
    {
        var buffer = new char[8192];
        var sb = new System.Text.StringBuilder();
        int totalRead = 0;
        int read;
        while ((read = await reader.ReadAsync(buffer, ct)) > 0)
        {
            totalRead += read * 2; // approximate byte count (UTF-16)
            if (totalRead > maxBytes)
            {
                sb.Append(buffer, 0, read);
                sb.Append($"\n\n[OUTPUT TRUNCATED - exceeded {maxBytes / 1024 / 1024}MB limit]");
                break;
            }
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }

    private static ExecutionResult FailResult(ExecutionRequest request, List<ExecutionLogEntry> logs,
        Stopwatch sw, string code, string message, string? stage)
    {
        sw.Stop();
        return new ExecutionResult(
            RunId: request.RunId,
            Status: ExecutionStatus.Failed,
            PlanArtifact: null, Logs: logs,
            Error: new ExecutionError(code, message, stage, null),
            DurationMs: (int)sw.ElapsedMilliseconds,
            TerraformVersion: null, ProviderVersions: null);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(dir);
            if (dirName.StartsWith(".")) continue;
            CopyDirectory(dir, Path.Combine(destDir, dirName));
        }
    }

    private void Log(List<ExecutionLogEntry> logs, string stage, Guid correlationId,
        string message, string level = "Information")
    {
        logs.Add(new ExecutionLogEntry(stage, DateTime.UtcNow, message, level, correlationId));
        if (level == "Error")
            _logger.LogError("[{Stage}] {Message}", stage, message.Length > 200 ? message[..200] : message);
        else
            _logger.LogInformation("[{Stage}] {Message}", stage, message.Length > 200 ? message[..200] : message);
    }
}

// Permission enforcement: handled by DeploymentModeMiddleware (local mode sets admin identity)
// and OrgScopeMiddleware (org context). In cloud mode, use ControllerPermissionExtensions for checks.
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/workspaces/{workspaceId:guid}/state")]
public class StateController : ControllerBase
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<StateController> _logger;

    public StateController(PlatformDbContext db, ILogger<StateController> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Read and parse the terraform.tfstate file from the workspace directory.
    /// Returns structured state data: resources, outputs, metadata.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetState(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = "Workspace not found" } });

        var orgClaim = User.FindFirst("org_id")?.Value;
        if (orgClaim != null && workspace.OrganizationId.ToString() != orgClaim)
            return Forbid();

        var tfDir = workspace.TerraformDirectoryPath;
        if (string.IsNullOrEmpty(tfDir) || !Directory.Exists(tfDir))
            return Ok(new { hasState = false, message = "Terraform directory not found" });

        // Check isolated workspace directory first (where apply writes state)
        var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspaceId.ToString());
        var statePath = Path.Combine(isolatedDir, "terraform.tfstate");
        
        // Fall back to original directory if isolated state doesn't exist
        if (!System.IO.File.Exists(statePath))
            statePath = Path.Combine(tfDir, "terraform.tfstate");
        if (!System.IO.File.Exists(statePath))
            return Ok(new { hasState = false, message = "No state file found. Run terraform apply to create state." });

        try
        {
            var stateJson = await System.IO.File.ReadAllTextAsync(statePath, ct);
            using var doc = JsonDocument.Parse(stateJson);
            var root = doc.RootElement;

            // Extract metadata
            var version = root.TryGetProperty("version", out var v) ? v.GetInt32() : 0;
            var tfVersion = root.TryGetProperty("terraform_version", out var tv) ? tv.GetString() : null;
            var serial = root.TryGetProperty("serial", out var s) ? s.GetInt64() : 0;
            var lineage = root.TryGetProperty("lineage", out var l) ? l.GetString() : null;

            // Extract resources
            var resources = new List<object>();
            if (root.TryGetProperty("resources", out var resourcesArr) && resourcesArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var res in resourcesArr.EnumerateArray())
                {
                    var mode = res.TryGetProperty("mode", out var m) ? m.GetString() : "managed";
                    var type = res.TryGetProperty("type", out var t) ? t.GetString() : "";
                    var name = res.TryGetProperty("name", out var n) ? n.GetString() : "";
                    var provider = res.TryGetProperty("provider", out var p) ? p.GetString() : "";

                    var instances = new List<object>();
                    if (res.TryGetProperty("instances", out var instArr) && instArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var inst in instArr.EnumerateArray())
                        {
                            var attributes = new Dictionary<string, object>();
                            if (inst.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var prop in attrs.EnumerateObject())
                                {
                                    attributes[prop.Name] = ConvertJsonElement(prop.Value);
                                }
                            }

                            var indexKey = inst.TryGetProperty("index_key", out var ik) ? ConvertJsonElement(ik) : null;

                            instances.Add(new
                            {
                                indexKey,
                                attributes,
                                schemaVersion = inst.TryGetProperty("schema_version", out var sv) ? sv.GetInt32() : 0,
                                sensitive = inst.TryGetProperty("sensitive_attributes", out var sa) 
                                    ? sa.ValueKind == JsonValueKind.Array 
                                        ? sa.EnumerateArray().Select(x => x.GetRawText()).ToList() 
                                        : new List<string>()
                                    : new List<string>()
                            });
                        }
                    }

                    resources.Add(new
                    {
                        mode,
                        type,
                        name,
                        provider = provider?.Split('/').LastOrDefault()?.TrimEnd('"', ']') ?? provider,
                        address = $"{type}.{name}",
                        instanceCount = instances.Count,
                        instances
                    });
                }
            }

            // Extract outputs
            var outputs = new Dictionary<string, object>();
            if (root.TryGetProperty("outputs", out var outputsObj) && outputsObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in outputsObj.EnumerateObject())
                {
                    var outputValue = prop.Value.TryGetProperty("value", out var ov) ? ConvertJsonElement(ov) : null;
                    var outputType = prop.Value.TryGetProperty("type", out var ot) 
                        ? (ot.ValueKind == JsonValueKind.String ? ot.GetString() : ot.GetRawText()) 
                        : "string";
                    var sensitive = prop.Value.TryGetProperty("sensitive", out var os) && os.GetBoolean();

                    outputs[prop.Name] = new
                    {
                        value = sensitive ? "***SENSITIVE***" : outputValue,
                        type = outputType,
                        sensitive
                    };
                }
            }

            var fileInfo = new FileInfo(statePath);

            return Ok(new
            {
                hasState = true,
                metadata = new
                {
                    version,
                    terraformVersion = tfVersion,
                    serial,
                    lineage,
                    lastModified = fileInfo.LastWriteTimeUtc,
                    sizeBytes = fileInfo.Length,
                },
                resourceCount = resources.Count,
                resources,
                outputCount = outputs.Count,
                outputs
            });
        }
        catch (JsonException ex)
        {
            return Ok(new { hasState = true, error = $"Failed to parse state file: {ex.Message}" });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = new { code = "STATE_READ_ERROR", message = ex.Message } });
        }
    }

    private static object? ConvertJsonElement(JsonElement el)
    {
        try
        {
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                JsonValueKind.Array => el.EnumerateArray().Select(ConvertJsonElement).ToList(),
                JsonValueKind.Object => el.EnumerateObject().ToDictionary(p => p.Name, p => ConvertJsonElement(p.Value)),
                _ => el.GetRawText()
            };
        }
        catch
        {
            return el.GetRawText();
        }
    }

    /// <summary>
    /// Sync state from AWS — runs terraform init, parses .tf files for resource declarations,
    /// and imports each discovered resource into state via terraform import.
    /// </summary>
    [HttpPost("sync")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> SyncState(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = "Workspace not found" } });

        var tfDir = workspace.TerraformDirectoryPath;
        if (string.IsNullOrEmpty(tfDir) || !Directory.Exists(tfDir))
            return BadRequest(new { error = new { code = "DIR_NOT_FOUND", message = "Terraform directory not found" } });

        var logs = new List<string>();
        int importedCount = 0, skippedCount = 0, failedCount = 0;

        try
        {
            // Build env vars from workspace variables
            var envVars = new Dictionary<string, string>
            {
                ["TF_IN_AUTOMATION"] = "true",
                ["TF_CLI_ARGS_init"] = "-backend=false",
            };

            var variables = await _db.WorkspaceVariables
                .Where(v => v.WorkspaceId == workspaceId)
                .ToListAsync(ct);

            foreach (var v in variables)
            {
                if (v.Category == "environment")
                    envVars[v.Key] = v.Value;
                else if (v.Category == "terraform")
                    envVars[$"TF_VAR_{v.Key}"] = v.Value;
            }

            // Auto-map AWS env vars to TF_VAR_ equivalents
            var awsMapping = new Dictionary<string, string[]>
            {
                ["AWS_ACCESS_KEY_ID"] = new[] { "access_key" },
                ["AWS_SECRET_ACCESS_KEY"] = new[] { "secret_key" },
                ["AWS_DEFAULT_REGION"] = new[] { "account_region", "region" },
            };
            foreach (var (envKey, tfVarNames) in awsMapping)
            {
                if (envVars.TryGetValue(envKey, out var envValue))
                    foreach (var tfVar in tfVarNames)
                        if (!envVars.ContainsKey($"TF_VAR_{tfVar}"))
                            envVars[$"TF_VAR_{tfVar}"] = envValue;
            }

            // Set up clean AWS config to prevent profile conflicts
            var emptyConfigDir = Path.Combine(Path.GetTempPath(), "tf-platform-empty-aws");
            Directory.CreateDirectory(emptyConfigDir);
            var awsRegion = envVars.GetValueOrDefault("AWS_DEFAULT_REGION", "us-east-1");
            System.IO.File.WriteAllText(Path.Combine(emptyConfigDir, "config"), $"[default]\nregion = {awsRegion}\n");
            if (envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var syncAk) && envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var syncSk))
                System.IO.File.WriteAllText(Path.Combine(emptyConfigDir, "credentials"), $"[default]\naws_access_key_id = {syncAk}\naws_secret_access_key = {syncSk}\n");
            envVars["AWS_CONFIG_FILE"] = Path.Combine(emptyConfigDir, "config");
            envVars["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(emptyConfigDir, "credentials");
            envVars.Remove("AWS_PROFILE");
            envVars.Remove("AWS_DEFAULT_PROFILE");

            // Set up isolated workspace directory
            var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspaceId.ToString());
            Directory.CreateDirectory(isolatedDir);

            // Copy .tf files to isolated directory
            foreach (var tfFile in Directory.GetFiles(tfDir, "*.tf"))
            {
                var destFile = Path.Combine(isolatedDir, Path.GetFileName(tfFile));
                System.IO.File.Copy(tfFile, destFile, overwrite: true);
            }
            // Copy .tfvars files if present
            foreach (var tfvarsFile in Directory.GetFiles(tfDir, "*.tfvars"))
            {
                var destFile = Path.Combine(isolatedDir, Path.GetFileName(tfvarsFile));
                System.IO.File.Copy(tfvarsFile, destFile, overwrite: true);
            }
            logs.Add($"Copied .tf files to isolated directory: {isolatedDir}");

            // Handle cloud {} block removal in isolated directory
            string? cloudBlockFile = null;
            string? cloudBlockOriginal = null;
            foreach (var tf in Directory.GetFiles(isolatedDir, "*.tf"))
            {
                var content = System.IO.File.ReadAllText(tf);
                if (content.Contains("cloud {"))
                {
                    cloudBlockFile = tf;
                    cloudBlockOriginal = content;
                    var modified = RemoveCloudBlock(content);
                    System.IO.File.WriteAllText(tf, modified);
                    logs.Add($"Removed cloud {{}} block from {Path.GetFileName(tf)}");
                    break;
                }
            }

            try
            {
                // Step 1: terraform init
                logs.Add("$ terraform init -no-color -input=false");
                var initResult = await RunCommandAsync("terraform", "init -no-color -input=false", isolatedDir, envVars, 120000, ct);
                logs.Add(initResult.Stdout);
                if (initResult.ExitCode != 0)
                {
                    logs.Add($"Init failed: {initResult.Stderr}");
                    return Ok(new { success = false, stage = "init", logs, error = initResult.Stderr, importedCount, skippedCount, failedCount });
                }
                logs.Add("✓ Init completed");

                // Step 2: Parse .tf files for resource declarations
                var resources = ParseResourceDeclarations(isolatedDir);
                logs.Add($"Found {resources.Count} resource declaration(s) in .tf files");

                // Step 3: For each resource, extract identifying attribute and attempt import
                foreach (var (resourceType, resourceName, resourceContent) in resources)
                {
                    var address = $"{resourceType}.{resourceName}";
                    var awsId = ExtractAwsIdentifier(resourceType, resourceName, resourceContent, isolatedDir);

                    if (awsId is null)
                    {
                        logs.Add($"SKIP {address} — cannot determine AWS identifier (unsupported type or depends on another resource)");
                        skippedCount++;
                        continue;
                    }

                    // Attempt terraform import
                    var importArgs = $"import -no-color -input=false {address} {awsId}";
                    logs.Add($"$ terraform import {address} {awsId}");
                    var importResult = await RunCommandAsync("terraform", importArgs, isolatedDir, envVars, 60000, ct);

                    if (importResult.ExitCode == 0)
                    {
                        logs.Add($"✓ Imported {address}");
                        importedCount++;
                    }
                    else
                    {
                        var errMsg = importResult.Stderr.Length > 0 ? importResult.Stderr : importResult.Stdout;
                        // Check if resource already exists in state
                        if (errMsg.Contains("Resource already managed") || errMsg.Contains("already exists in the state"))
                        {
                            logs.Add($"SKIP {address} — already in state");
                            skippedCount++;
                        }
                        else
                        {
                            logs.Add($"FAIL {address} — {errMsg.Trim().Split('\n').LastOrDefault()?.Trim() ?? errMsg.Trim()}");
                            failedCount++;
                        }
                    }
                }

                logs.Add($"✓ Import complete: {importedCount} imported, {skippedCount} skipped, {failedCount} failed");

                return Ok(new { success = failedCount == 0, logs, importedCount, skippedCount, failedCount });
            }
            finally
            {
                // Restore cloud block in isolated dir (not strictly needed but keeps it clean)
                if (cloudBlockFile is not null && cloudBlockOriginal is not null)
                    System.IO.File.WriteAllText(cloudBlockFile, cloudBlockOriginal);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "State sync failed for workspace {WorkspaceId}", workspaceId);
            return Ok(new { success = false, stage = "error", logs, error = ex.Message, importedCount, skippedCount, failedCount });
        }
    }

    /// <summary>
    /// Parse all .tf files in a directory and extract resource declarations.
    /// Returns list of (resourceType, resourceName, blockContent).
    /// </summary>
    private static List<(string Type, string Name, string Content)> ParseResourceDeclarations(string directory)
    {
        var results = new List<(string, string, string)>();
        var resourcePattern = new Regex(
            @"resource\s+""([^""]+)""\s+""([^""]+)""\s*\{",
            RegexOptions.Compiled);

        foreach (var tfFile in Directory.GetFiles(directory, "*.tf"))
        {
            var content = System.IO.File.ReadAllText(tfFile);
            var matches = resourcePattern.Matches(content);

            foreach (Match match in matches)
            {
                var resourceType = match.Groups[1].Value;
                var resourceName = match.Groups[2].Value;

                // Extract the block content (everything between the opening { and matching })
                var blockStart = match.Index + match.Length - 1; // position of opening {
                var blockContent = ExtractBlock(content, blockStart);

                results.Add((resourceType, resourceName, blockContent));
            }
        }

        return results;
    }

    /// <summary>
    /// Extract content between matching braces starting at the given position.
    /// </summary>
    private static string ExtractBlock(string content, int openBraceIndex)
    {
        var braceCount = 0;
        var endIdx = openBraceIndex;
        for (var i = openBraceIndex; i < content.Length; i++)
        {
            if (content[i] == '{') braceCount++;
            else if (content[i] == '}')
            {
                braceCount--;
                if (braceCount == 0) { endIdx = i; break; }
            }
        }
        return content[(openBraceIndex + 1)..endIdx];
    }

    /// <summary>
    /// Extract the AWS identifier for a resource based on its type and config block content.
    /// Returns null if the resource should be skipped (unsupported type or depends on another resource).
    /// </summary>
    private static string? ExtractAwsIdentifier(string resourceType, string resourceName, string blockContent, string directory)
    {
        // Resource types that should be skipped
        if (resourceType == "random_id" || resourceType == "random_string" || resourceType == "random_pet")
            return null;

        // Resources that depend on other resources (references like aws_xxx.yyy.id)
        if (resourceType == "aws_s3_bucket_versioning" || resourceType == "aws_s3_bucket_acl" ||
            resourceType == "aws_s3_bucket_policy" || resourceType == "aws_s3_bucket_lifecycle_configuration")
            return null;

        // Determine which attribute holds the identifier
        var identifierAttr = resourceType switch
        {
            "aws_s3_bucket" => "bucket",
            "aws_iam_role" => "name",
            "aws_sqs_queue" => "name",
            "aws_sns_topic" => "name",
            "aws_dynamodb_table" => "name",
            "aws_iam_policy" => "arn",
            "aws_lambda_function" => "function_name",
            "aws_security_group" => "name",
            "aws_vpc" => "id",
            _ => "name" // Default: try "name" attribute
        };

        // Parse the attribute value from the block content
        var attrPattern = new Regex(
            $@"{Regex.Escape(identifierAttr)}\s*=\s*""([^""]+)""",
            RegexOptions.Compiled);

        var attrMatch = attrPattern.Match(blockContent);
        if (!attrMatch.Success)
            return null;

        var rawValue = attrMatch.Groups[1].Value;

        // If the value contains interpolation like ${random_id.suffix.hex}, try to resolve it
        if (rawValue.Contains("${"))
        {
            // Cannot resolve interpolations without running terraform — skip
            return null;
        }

        // If the value references another resource (e.g., aws_s3_bucket.xxx.id), skip
        if (Regex.IsMatch(rawValue, @"^[a-z_]+\.[a-z_]+\."))
            return null;

        return rawValue;
    }

    private static string RemoveCloudBlock(string content)
    {
        var idx = content.IndexOf("cloud {");
        if (idx < 0) return content;
        var lineStart = content.LastIndexOf('\n', idx);
        if (lineStart < 0) lineStart = 0; else lineStart++;
        var braceCount = 0;
        var endIdx = idx;
        for (var i = idx; i < content.Length; i++)
        {
            if (content[i] == '{') braceCount++;
            else if (content[i] == '}') { braceCount--; if (braceCount == 0) { endIdx = i + 1; break; } }
        }
        if (endIdx < content.Length && content[endIdx] == '\r') endIdx++;
        if (endIdx < content.Length && content[endIdx] == '\n') endIdx++;
        return content[..lineStart] + content[endIdx..];
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCommandAsync(
        string fileName, string arguments, string workingDir, Dictionary<string, string> envVars, int timeoutMs, CancellationToken ct)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var (key, value) in envVars)
            process.StartInfo.EnvironmentVariables[key] = value;

        process.Start();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);
        await Task.WhenAll(stdoutTask, stderrTask);
        await process.WaitForExitAsync(cts.Token);
        return (process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }

    /// <summary>Reset workspace — clear state files and isolated directory</summary>
    [HttpPost("reset")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ResetState(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
            return NotFound(new { error = "Workspace not found" });

        var cleaned = new List<string>();

        // Delete state from isolated directory
        var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspaceId.ToString());
        if (Directory.Exists(isolatedDir))
        {
            var stateFile = Path.Combine(isolatedDir, "terraform.tfstate");
            var backupFile = Path.Combine(isolatedDir, "terraform.tfstate.backup");
            var planFile = Path.Combine(isolatedDir, "tfplan");
            if (System.IO.File.Exists(stateFile)) { System.IO.File.Delete(stateFile); cleaned.Add("Deleted isolated state file"); }
            if (System.IO.File.Exists(backupFile)) { System.IO.File.Delete(backupFile); cleaned.Add("Deleted isolated backup"); }
            if (System.IO.File.Exists(planFile)) { System.IO.File.Delete(planFile); cleaned.Add("Deleted stale plan file"); }
            // Delete .terraform directory to force re-init
            var tfDir = Path.Combine(isolatedDir, ".terraform");
            if (Directory.Exists(tfDir)) { Directory.Delete(tfDir, true); cleaned.Add("Deleted .terraform cache"); }
        }

        // Delete state from source directory
        var sourceDir = workspace.TerraformDirectoryPath;
        if (Directory.Exists(sourceDir))
        {
            var stateFile = Path.Combine(sourceDir, "terraform.tfstate");
            var backupFile = Path.Combine(sourceDir, "terraform.tfstate.backup");
            if (System.IO.File.Exists(stateFile)) { System.IO.File.Delete(stateFile); cleaned.Add("Deleted source state file"); }
            if (System.IO.File.Exists(backupFile)) { System.IO.File.Delete(backupFile); cleaned.Add("Deleted source backup"); }
        }

        // Unlock workspace if locked
        if (workspace.IsLocked)
        {
            workspace.IsLocked = false;
            workspace.LockedBy = null;
            workspace.LockedAt = null;
            workspace.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            cleaned.Add("Unlocked workspace");
        }

        return Ok(new { success = true, cleaned, message = $"Workspace reset complete. {cleaned.Count} items cleaned." });
    }
}

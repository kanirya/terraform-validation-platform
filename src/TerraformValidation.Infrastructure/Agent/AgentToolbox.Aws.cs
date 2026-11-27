using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.CloudTrail;
using Amazon.CloudTrail.Model;
using Amazon.DynamoDBv2.Model;
using Amazon.EC2.Model;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.S3.Model;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Aws;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Agent;

/// <summary>A write API call recorded by CloudTrail.</summary>
public sealed record AgentTrailEvent(DateTime Time, string EventName, string Source, string User, string? SourceIp, string? ErrorCode, List<string> Resources);

public sealed partial class AgentToolbox
{
    // ------------------------------------------------------------------------------------------
    // Workspace tools
    // ------------------------------------------------------------------------------------------

    private async Task<AgentToolResult> GetWorkspaceInfoAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var ws = ctx.Workspace;
        var files = EnumerateWorkspaceFiles(ctx.SourceDir).Select(f => Path.GetRelativePath(ctx.SourceDir, f).Replace('\\', '/')).ToList();
        var statePath = StatePath(ctx);
        var plan = ctx.Session.LastPlan;
        var info = new
        {
            workspace = ws.Name,
            environment = ws.EnvironmentName,
            tier = ws.EnvironmentTier,
            source = ws.SourceType,
            directory = ctx.SourceDir,
            locked = ws.IsLocked,
            target = ctx.LocalStack ? "localstack (emulator)" : "aws (the workspace's real AWS account)",
            mode = ctx.Session.Mode == AgentModes.Auto ? "auto (file edits run immediately and can be reverted)" : "ask (every change needs the user's approval)",
            userCanChangeFiles = ctx.Session.CanChangeFiles,
            userCanApply = ctx.Session.CanApply,
            realAwsApplyEnabled = _flags.AllowRealAwsApply,
            localStackEnabled = _flags.EnableLocalstack,
            awsCredentials = ctx.Variables.Environment.ContainsKey("AWS_ACCESS_KEY_ID") || ctx.Variables.Terraform.ContainsKey("access_key")
                ? "configured on the workspace" : "none on the workspace (the server's default credentials are used)",
            stateFile = File.Exists(statePath) ? "present" : "none yet",
            terraformFiles = files.Where(f => f.EndsWith(".tf") || f.EndsWith(".tfvars") || f.EndsWith(".json")).Take(100).ToList(),
            otherFileCount = files.Count(f => !(f.EndsWith(".tf") || f.EndsWith(".tfvars") || f.EndsWith(".json"))),
            savedPlan = plan is null ? null : new { plan.Target, plan.Summary, stale = plan.ConfigHash != ConfigHash(ctx.SourceDir), plan.CreatedAt },
        };
        await Task.CompletedTask;
        return AgentToolResult.Ok(Json(info));
    }

    private async Task<AgentToolResult> GetRecentRunsAsync(AgentToolContext ctx, ToolArgs args, CancellationToken ct)
    {
        var limit = Math.Clamp(args.Int("limit") ?? 5, 1, 20);
        var runs = await _workspaces.ListRunsForWorkspaceAsync(ctx.Workspace.Id, ctx.Workspace.TerraformDirectoryPath, ct);
        var recent = (runs ?? new()).OrderByDescending(r => r.CreatedAt).Take(limit).ToList();
        if (recent.Count == 0) return AgentToolResult.Ok("This workspace has no runs yet. start_pipeline_run starts one.");

        var sb = new StringBuilder();
        foreach (var run in recent)
        {
            sb.Append($"- run {run.Id} {run.CreatedAt:u}: {run.Status} ({run.ExecutionMode}, stage {run.CurrentStage}");
            if (run.DurationMs is { } ms) sb.Append($", {ms / 1000.0:0.#}s");
            sb.Append(')');
            if (run.ApplyStatus is not null) sb.Append($", apply {run.ApplyStatus}");
            sb.AppendLine();
            if (run.Error is not null) sb.AppendLine($"  error {run.Error.Code}: {run.Error.Message}");
            if (run.ApplyError is not null) sb.AppendLine($"  apply error: {Tail(run.ApplyError, 800)}");
            if (run.PlanJson is not null && run.Status == RunStatus.Success)
            {
                try
                {
                    using var doc = JsonDocument.Parse(PlanSensitiveValueMasker.Mask(run.PlanJson) ?? "{}");
                    var s = _planAnalyzer.Analyze(doc).Summary;
                    sb.AppendLine($"  plan: {s.Creates} to add, {s.Updates} to change, {s.Destroys} to destroy");
                }
                catch { /* older or partial plans */ }
            }
        }
        return AgentToolResult.Ok(sb.ToString().TrimEnd());
    }

    private AgentToolResult GetWatchFindings(AgentToolContext ctx)
    {
        var findings = _store.GetFindings(ctx.Workspace.Id);
        var open = findings.Findings.Where(f => f.ResolvedAt is null).OrderBy(f => SeverityRank(f.Severity)).ToList();
        var last = findings.History.LastOrDefault();
        var sb = new StringBuilder(last is null
            ? "The watcher has not checked this workspace yet."
            : $"Last watcher check {last.At:u}: {last.Status}. {last.Summary}");
        if (open.Count == 0) sb.Append("\nNo open findings.");
        foreach (var f in open.Take(60))
        {
            sb.Append($"\n- [{f.Severity}] {f.Kind} {f.Resource}: {f.Title}");
            if (!string.IsNullOrWhiteSpace(f.Detail)) sb.Append($" ({f.Detail})");
            if (f.ChangedBy is not null) sb.Append($" Changed by: {f.ChangedBy}.");
        }
        return AgentToolResult.Ok(sb.ToString());
    }

    internal static int SeverityRank(string severity) => severity switch
    {
        "critical" => 0, "high" => 1, "medium" => 2, "low" => 3, _ => 4,
    };

    private async Task<AgentToolResult> StartPipelineRunAsync(AgentToolContext ctx, ToolArgs args, CancellationToken ct)
    {
        var initiatedBy = string.IsNullOrWhiteSpace(ctx.Session.UserId) ? "ai-agent" : ctx.Session.UserId;
        var runId = await _workspaces.TriggerRunAsync(ctx.Workspace.Id, ct, args.Bool("refresh_first"), initiatedBy.Length > 200 ? initiatedBy[..200] : initiatedBy);
        return AgentToolResult.Ok($"Started plan-only run {runId}. It usually takes a minute or two; check it with get_recent_runs.");
    }

    // ------------------------------------------------------------------------------------------
    // Live AWS
    // ------------------------------------------------------------------------------------------

    private string TargetName(AgentToolContext ctx) => ctx.LocalStack ? AgentTargets.LocalStack : AgentTargets.Aws;

    private async Task<AgentToolResult> AwsListResourcesAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var report = await _scanner.ScanLiveResourcesAsync(ctx.Workspace.Id, TargetName(ctx), ct);
        var sb = new StringBuilder($"Status: {report.Status}. {report.Summary}");
        foreach (var r in report.Resources.Take(150))
            sb.Append($"\n- {r.ResourceType} {r.ResourceId}{(r.Name != r.ResourceId ? $" ({r.Name})" : "")} status={r.Status} {(r.InState ? "in state" : "NOT in this workspace's state")}");
        if (report.Resources.Count > 150) sb.Append($"\n... {report.Resources.Count - 150} more");
        return AgentToolResult.Ok(sb.ToString());
    }

    private async Task<AgentToolResult> AwsCompareStateAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var r = await _scanner.CompareStateWithLiveAsync(ctx.Workspace.Id, TargetName(ctx), ct);
        return AgentToolResult.Ok(FormatDrift(r));
    }

    internal static string FormatDrift(StateDriftReport r)
    {
        var sb = new StringBuilder($"Status: {r.Status}. In state: {r.TotalInState}, live: {r.TotalLive}, matched: {r.Matched}, drifted: {r.Drifted}, " +
                                   $"missing from AWS: {r.Missing}, live but not in this state: {r.Orphaned}.");
        if (r.DriftedResources.Count > 0)
        {
            sb.Append("\nDrifted (live differs from state):");
            foreach (var d in r.DriftedResources)
                foreach (var p in d.Drifts)
                    sb.Append($"\n- {d.Address} ({d.ResourceId}): {p.Property} expected {p.Expected}, actual {p.Actual}");
        }
        var missing = r.MissingFromAws.Where(m => !m.StartsWith("Scan errors:")).ToList();
        if (missing.Count > 0)
        {
            sb.Append("\nIn state but not found in AWS (deleted outside Terraform?):");
            foreach (var m in missing) sb.Append($"\n- {m}");
        }
        foreach (var e in r.MissingFromAws.Where(m => m.StartsWith("Scan errors:"))) sb.Append('\n').Append(e);
        if (r.OrphanedInAws.Count > 0)
        {
            sb.Append($"\nLive but not in this workspace's state (may belong to other workspaces), first {Math.Min(30, r.OrphanedInAws.Count)}:");
            foreach (var o in r.OrphanedInAws.Take(30)) sb.Append($"\n- {o.ResourceType} {o.ResourceId}");
        }
        return sb.ToString();
    }

    private async Task<AgentToolResult> AwsSecurityAuditAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var r = await _scanner.RunSecurityAuditAsync(ctx.Workspace.Id, TargetName(ctx), ct);
        var sb = new StringBuilder($"Status: {r.Status}. Overall risk: {r.OverallRisk}. Critical {r.Summary.Critical}, high {r.Summary.High}, " +
                                   $"medium {r.Summary.Medium}, low {r.Summary.Low}, checks passed {r.Summary.Passed}.");
        foreach (var f in r.Findings.OrderBy(f => SeverityRank(f.Severity)).Take(80))
            sb.Append($"\n- [{f.Severity}] {f.Category} {f.Resource}: {f.Issue}. Fix: {f.Remediation}{(f.CisControl is null ? "" : $" ({f.CisControl})")}");
        return AgentToolResult.Ok(sb.ToString());
    }

    private async Task<AgentToolResult> AwsCostScanAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var r = await _scanner.ScanCostOptimizationsAsync(ctx.Workspace.Id, TargetName(ctx), ct);
        var sb = new StringBuilder($"Status: {r.Status}. Estimated monthly cost of scanned resources: about ${r.EstimatedMonthlyCost:0.##}. Potential savings: about ${r.PotentialSavings:0.##} per month.");
        foreach (var f in r.Findings.Take(60))
            sb.Append($"\n- {f.ResourceType} {f.Resource}: {f.Issue}. {f.Recommendation} (now ~${f.CurrentMonthlyCost:0.##}/month, after ~${f.OptimizedMonthlyCost:0.##})");
        return AgentToolResult.Ok(sb.ToString());
    }

    private async Task<(AwsResourceScanner.ScanContext? Context, string? Error)> ScanContextAsync(AgentToolContext ctx, CancellationToken ct)
    {
        if (_scanner is not AwsResourceScanner aws) return (null, "Live AWS access is not available on this server.");
        var sc = await aws.CreateContextAsync(ctx.Workspace.Id, TargetName(ctx), ct);
        return sc is null ? (null, "The workspace was not found.") : (sc, null);
    }

    private async Task<AgentToolResult> AwsDescribeAsync(AgentToolContext ctx, ToolArgs args, CancellationToken ct)
    {
        var type = (args.Str("resource_type") ?? "").Trim().ToLowerInvariant();
        if (type.StartsWith("aws_")) type = type[4..];
        if (type == "instance") type = "ec2_instance";
        var id = args.Str("id")?.Trim();
        if (string.IsNullOrEmpty(id)) return AgentToolResult.Error("id is required.");

        var (sc, error) = await ScanContextAsync(ctx, ct);
        if (sc is null) return AgentToolResult.Error(error!);
        var result = new JsonObject { ["target"] = sc.Describe(), ["resource_type"] = type, ["id"] = id };
        try
        {
            switch (type)
            {
                case "s3_bucket": await DescribeBucketAsync(sc, id, result, ct); break;
                case "ec2_instance": await DescribeInstanceAsync(sc, id, result, ct); break;
                case "security_group": await DescribeSecurityGroupAsync(sc, id, result, ct); break;
                case "iam_role": await DescribeRoleAsync(sc, id, result, ct); break;
                case "dynamodb_table": await DescribeTableAsync(sc, id, result, ct); break;
                default:
                    return AgentToolResult.Error("resource_type must be s3_bucket, ec2_instance, security_group, iam_role or dynamodb_table.");
            }
        }
        catch (AmazonServiceException ex) when (IsNotFound(ex))
        {
            return AgentToolResult.Error($"{type} '{id}' was not found in {sc.Describe()} ({ex.ErrorCode}).");
        }
        catch (AmazonServiceException ex)
        {
            return AgentToolResult.Error($"AWS returned an error for {type} '{id}': {ex.ErrorCode} {ex.Message}");
        }
        return AgentToolResult.Ok(result.ToJsonString(Indented));
    }

    private static bool IsNotFound(AmazonServiceException ex) =>
        ex.StatusCode == HttpStatusCode.NotFound || (ex.ErrorCode ?? "").Contains("NotFound", StringComparison.OrdinalIgnoreCase) ||
        (ex.ErrorCode ?? "").StartsWith("NoSuch", StringComparison.OrdinalIgnoreCase) || ex.ErrorCode == "InvalidGroup.NotFound";

    /// <summary>Reads one optional part of a resource; a missing configuration is reported, not thrown.</summary>
    private static async Task Part(JsonObject target, string name, Func<Task<JsonNode?>> read)
    {
        try { target[name] = await read(); }
        catch (AmazonServiceException ex) when (ex.ErrorCode is "NoSuchBucket") { throw; }
        catch (AmazonServiceException ex) when (IsNotFound(ex)) { target[name] = "not configured"; }
        catch (Exception ex) { target[name] = "unavailable: " + ex.Message; }
    }

    private static JsonObject Tags(IEnumerable<(string Key, string Value)>? tags)
    {
        var o = new JsonObject();
        foreach (var (k, v) in tags ?? []) o[k] = v;
        return o;
    }

    private static async Task DescribeBucketAsync(AwsResourceScanner.ScanContext sc, string bucket, JsonObject o, CancellationToken ct)
    {
        using var s3 = sc.S3();
        var location = await s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = bucket }, ct);
        o["region"] = string.IsNullOrEmpty(location.Location?.Value) ? "us-east-1" : location.Location.Value;
        await Part(o, "versioning", async () =>
        {
            var v = await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct);
            return v.VersioningConfig?.Status?.Value ?? "Disabled";
        });
        await Part(o, "encryption", async () =>
        {
            var e = await s3.GetBucketEncryptionAsync(new GetBucketEncryptionRequest { BucketName = bucket }, ct);
            var rule = e.ServerSideEncryptionConfiguration?.ServerSideEncryptionRules?.FirstOrDefault()?.ServerSideEncryptionByDefault;
            return rule is null ? "none" : $"{rule.ServerSideEncryptionAlgorithm?.Value}{(string.IsNullOrEmpty(rule.ServerSideEncryptionKeyManagementServiceKeyId) ? "" : " key " + rule.ServerSideEncryptionKeyManagementServiceKeyId)}";
        });
        await Part(o, "public_access_block", async () =>
        {
            var p = (await s3.GetPublicAccessBlockAsync(new GetPublicAccessBlockRequest { BucketName = bucket }, ct)).PublicAccessBlockConfiguration;
            return p is null ? "not configured" : new JsonObject
            {
                ["block_public_acls"] = p.BlockPublicAcls,
                ["ignore_public_acls"] = p.IgnorePublicAcls,
                ["block_public_policy"] = p.BlockPublicPolicy,
                ["restrict_public_buckets"] = p.RestrictPublicBuckets,
            };
        });
        await Part(o, "policy_is_public", async () =>
            (await s3.GetBucketPolicyStatusAsync(new GetBucketPolicyStatusRequest { BucketName = bucket }, ct)).PolicyStatus?.IsPublic);
        await Part(o, "lifecycle_rules", async () =>
            (await s3.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket }, ct)).Configuration?.Rules?.Count ?? 0);
        await Part(o, "tags", async () =>
            Tags((await s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket }, ct)).TagSet?.Select(t => (t.Key, t.Value))));
    }

    private static async Task DescribeInstanceAsync(AwsResourceScanner.ScanContext sc, string id, JsonObject o, CancellationToken ct)
    {
        using var ec2 = sc.Ec2();
        var request = id.StartsWith("i-", StringComparison.Ordinal)
            ? new DescribeInstancesRequest { InstanceIds = new List<string> { id } }
            : new DescribeInstancesRequest { Filters = new List<Amazon.EC2.Model.Filter> { new() { Name = "tag:Name", Values = new List<string> { id } } } };
        var response = await ec2.DescribeInstancesAsync(request, ct);
        var inst = (response.Reservations ?? new()).SelectMany(r => r.Instances ?? new()).FirstOrDefault()
                   ?? throw new AmazonServiceException("not found") { ErrorCode = "InvalidInstanceID.NotFound" };
        o["instance_id"] = inst.InstanceId;
        o["instance_type"] = inst.InstanceType?.Value;
        o["state"] = inst.State?.Name?.Value;
        o["availability_zone"] = inst.Placement?.AvailabilityZone;
        o["ami"] = inst.ImageId;
        o["vpc_id"] = inst.VpcId;
        o["subnet_id"] = inst.SubnetId;
        o["private_ip"] = inst.PrivateIpAddress;
        o["public_ip"] = inst.PublicIpAddress;
        o["iam_instance_profile"] = inst.IamInstanceProfile?.Arn;
        o["launch_time"] = inst.LaunchTime?.ToString("u");
        o["metadata_http_tokens"] = inst.MetadataOptions?.HttpTokens?.Value;
        o["monitoring"] = inst.Monitoring?.State?.Value;
        o["security_groups"] = new JsonArray((inst.SecurityGroups ?? new()).Select(g => (JsonNode?)JsonValue.Create($"{g.GroupId} ({g.GroupName})")).ToArray());
        o["volumes"] = new JsonArray((inst.BlockDeviceMappings ?? new()).Select(b => (JsonNode?)JsonValue.Create($"{b.DeviceName}: {b.Ebs?.VolumeId}")).ToArray());
        o["tags"] = Tags(inst.Tags?.Select(t => (t.Key, t.Value)));
    }

    private static async Task DescribeSecurityGroupAsync(AwsResourceScanner.ScanContext sc, string id, JsonObject o, CancellationToken ct)
    {
        using var ec2 = sc.Ec2();
        var request = id.StartsWith("sg-", StringComparison.Ordinal)
            ? new DescribeSecurityGroupsRequest { GroupIds = new List<string> { id } }
            : new DescribeSecurityGroupsRequest { Filters = new List<Amazon.EC2.Model.Filter> { new() { Name = "group-name", Values = new List<string> { id } } } };
        var sg = (await ec2.DescribeSecurityGroupsAsync(request, ct)).SecurityGroups?.FirstOrDefault()
                 ?? throw new AmazonServiceException("not found") { ErrorCode = "InvalidGroup.NotFound" };
        o["group_id"] = sg.GroupId;
        o["name"] = sg.GroupName;
        o["description"] = sg.Description;
        o["vpc_id"] = sg.VpcId;
        o["ingress"] = Rules(sg.IpPermissions);
        o["egress"] = Rules(sg.IpPermissionsEgress);
        o["tags"] = Tags(sg.Tags?.Select(t => (t.Key, t.Value)));

        static JsonArray Rules(List<IpPermission>? permissions)
        {
            var list = new JsonArray();
            foreach (var p in permissions ?? new())
            {
                var sources = (p.Ipv4Ranges ?? new()).Select(r => r.CidrIp)
                    .Concat((p.Ipv6Ranges ?? new()).Select(r => r.CidrIpv6))
                    .Concat((p.UserIdGroupPairs ?? new()).Select(g => g.GroupId))
                    .Concat((p.PrefixListIds ?? new()).Select(pl => pl.Id));
                var ports = p.IpProtocol == "-1" ? "all" : p.FromPort == p.ToPort ? $"{p.FromPort}" : $"{p.FromPort}-{p.ToPort}";
                list.Add($"{(p.IpProtocol == "-1" ? "all protocols" : p.IpProtocol)} ports {ports} from {string.Join(", ", sources)}");
            }
            return list;
        }
    }

    private static async Task DescribeRoleAsync(AwsResourceScanner.ScanContext sc, string id, JsonObject o, CancellationToken ct)
    {
        using var iam = sc.Iam();
        var name = id.Contains(":role/") ? id[(id.LastIndexOf('/') + 1)..] : id;
        var role = (await iam.GetRoleAsync(new GetRoleRequest { RoleName = name }, ct)).Role;
        o["arn"] = role.Arn;
        o["path"] = role.Path;
        o["description"] = role.Description;
        o["created"] = role.CreateDate?.ToString("u");
        o["max_session_duration"] = role.MaxSessionDuration;
        o["trust_policy"] = role.AssumeRolePolicyDocument is null ? null : WebUtility.UrlDecode(role.AssumeRolePolicyDocument);
        o["tags"] = Tags(role.Tags?.Select(t => (t.Key, t.Value)));
        await Part(o, "attached_policies", async () =>
            new JsonArray(((await iam.ListAttachedRolePoliciesAsync(new ListAttachedRolePoliciesRequest { RoleName = name }, ct)).AttachedPolicies ?? new())
                .Select(p => (JsonNode?)JsonValue.Create(p.PolicyArn)).ToArray()));
        await Part(o, "inline_policies", async () =>
            new JsonArray(((await iam.ListRolePoliciesAsync(new ListRolePoliciesRequest { RoleName = name }, ct)).PolicyNames ?? new())
                .Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()));
    }

    private static async Task DescribeTableAsync(AwsResourceScanner.ScanContext sc, string name, JsonObject o, CancellationToken ct)
    {
        using var dynamo = sc.Dynamo();
        var t = (await dynamo.DescribeTableAsync(new DescribeTableRequest { TableName = name }, ct)).Table;
        o["arn"] = t.TableArn;
        o["status"] = t.TableStatus?.Value;
        o["billing_mode"] = t.BillingModeSummary?.BillingMode?.Value ?? "PROVISIONED";
        o["keys"] = new JsonArray((t.KeySchema ?? new()).Select(k => (JsonNode?)JsonValue.Create($"{k.AttributeName} ({k.KeyType?.Value})")).ToArray());
        o["read_capacity"] = t.ProvisionedThroughput?.ReadCapacityUnits;
        o["write_capacity"] = t.ProvisionedThroughput?.WriteCapacityUnits;
        o["item_count"] = t.ItemCount;
        o["size_bytes"] = t.TableSizeBytes;
        o["encryption"] = t.SSEDescription?.Status?.Value ?? "AWS owned key (default)";
        o["stream_enabled"] = t.StreamSpecification?.StreamEnabled;
        o["deletion_protection"] = t.DeletionProtectionEnabled;
        o["global_secondary_indexes"] = new JsonArray((t.GlobalSecondaryIndexes ?? new()).Select(g => (JsonNode?)JsonValue.Create(g.IndexName)).ToArray());
        await Part(o, "point_in_time_recovery", async () =>
            (await dynamo.DescribeContinuousBackupsAsync(new DescribeContinuousBackupsRequest { TableName = name }, ct))
                .ContinuousBackupsDescription?.PointInTimeRecoveryDescription?.PointInTimeRecoveryStatus?.Value);
    }

    // ------------------------------------------------------------------------------------------
    // CloudTrail
    // ------------------------------------------------------------------------------------------

    private async Task<AgentToolResult> AwsRecentChangesAsync(AgentToolContext ctx, ToolArgs args, CancellationToken ct)
    {
        var (sc, error) = await ScanContextAsync(ctx, ct);
        if (sc is null) return AgentToolResult.Error(error!);
        var hours = Math.Clamp(args.Int("hours") ?? 24, 1, 168);
        var resource = args.Str("resource_name")?.Trim();
        var (events, lookupError) = await LookupTrailAsync(sc, resource, hours, 60, ct);
        if (lookupError is not null)
            return AgentToolResult.Error($"CloudTrail could not be read in {sc.Describe()}: {lookupError}" +
                                         (ctx.LocalStack ? " (LocalStack Community does not provide CloudTrail.)" : " The credentials need cloudtrail:LookupEvents."));
        if (events.Count == 0)
            return AgentToolResult.Ok($"No write events in the last {hours} hours{(resource is null ? "" : $" for {resource}")}. CloudTrail can take up to 15 minutes to record an event.");
        var sb = new StringBuilder($"{events.Count} write events in the last {hours} hours{(resource is null ? "" : $" for {resource}")}, newest first:");
        foreach (var e in events)
        {
            sb.Append($"\n- {e.Time:u} {e.EventName} ({e.Source}) by {e.User}");
            if (e.SourceIp is not null) sb.Append($" from {e.SourceIp}");
            if (e.ErrorCode is not null) sb.Append($" FAILED: {e.ErrorCode}");
            if (e.Resources.Count > 0) sb.Append($" on {string.Join(", ", e.Resources.Take(4))}");
        }
        return AgentToolResult.Ok(sb.ToString());
    }

    /// <summary>Write events from CloudTrail (newest first), optionally for one resource.</summary>
    public static async Task<(List<AgentTrailEvent> Events, string? Error)> LookupTrailAsync(
        AwsResourceScanner.ScanContext sc, string? resourceName, int hours, int max, CancellationToken ct)
    {
        try
        {
            using var trail = sc.CloudTrail();
            var request = new LookupEventsRequest
            {
                StartTime = DateTime.UtcNow.AddHours(-hours),
                EndTime = DateTime.UtcNow,
                MaxResults = 50,
                LookupAttributes = new List<LookupAttribute>
                {
                    string.IsNullOrWhiteSpace(resourceName)
                        ? new LookupAttribute { AttributeKey = LookupAttributeKey.ReadOnly, AttributeValue = "false" }
                        : new LookupAttribute { AttributeKey = LookupAttributeKey.ResourceName, AttributeValue = resourceName },
                },
            };
            var events = new List<AgentTrailEvent>();
            for (var page = 0; page < 4 && events.Count < max; page++)
            {
                var response = await trail.LookupEventsAsync(request, ct);
                foreach (var e in response.Events ?? new())
                {
                    if (string.Equals(e.ReadOnly, "true", StringComparison.OrdinalIgnoreCase)) continue;
                    string? arn = null, ip = null, errorCode = null;
                    try
                    {
                        if (e.CloudTrailEvent is not null && JsonNode.Parse(e.CloudTrailEvent) is JsonObject detail)
                        {
                            arn = detail["userIdentity"]?["arn"]?.GetValue<string>();
                            ip = detail["sourceIPAddress"]?.GetValue<string>();
                            errorCode = detail["errorCode"]?.GetValue<string>();
                        }
                    }
                    catch (Exception) { /* keep the summary fields */ }
                    events.Add(new AgentTrailEvent(
                        e.EventTime ?? DateTime.UtcNow,
                        e.EventName ?? "",
                        (e.EventSource ?? "").Replace(".amazonaws.com", ""),
                        arn ?? e.Username ?? "unknown",
                        ip,
                        errorCode,
                        (e.Resources ?? new()).Select(r => r.ResourceName).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList()));
                }
                if (string.IsNullOrEmpty(response.NextToken)) break;
                request.NextToken = response.NextToken;
            }
            return (events.OrderByDescending(e => e.Time).Take(max).ToList(), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (new List<AgentTrailEvent>(), ex.Message);
        }
    }
}

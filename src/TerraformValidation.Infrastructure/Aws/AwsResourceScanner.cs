using System.Net;
using System.Text.Json;
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.EC2;
using Amazon.EC2.Model;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Execution;

namespace TerraformValidation.Infrastructure.Aws;

/// <summary>
/// Compares a workspace's Terraform state with what actually exists in AWS, and audits the account
/// for security and cost issues.
/// <para>
/// Scans use <b>the workspace's own AWS credentials and region</b> (from its variables and variable
/// sets), not the server's default credentials, so the state is compared with the account it was
/// applied to. Target "localstack" scans the emulator and compares it with the local-apply state.
/// Every list call is paginated, and API errors are reported in the result instead of being hidden
/// behind an empty "success".
/// </para>
/// </summary>
public class AwsResourceScanner : IAwsResourceScanner
{
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IVariableMerger? _variableMerger;
    private readonly PlatformConfig _platform;
    private readonly ILogger<AwsResourceScanner> _logger;

    public AwsResourceScanner(
        AwsClientFactory factory,
        IWorkspaceRepository workspaceRepo,
        ILogger<AwsResourceScanner> logger,
        IVariableMerger? variableMerger = null,
        IOptions<PlatformConfig>? platform = null)
    {
        _workspaceRepo = workspaceRepo;
        _logger = logger;
        _variableMerger = variableMerger;
        _platform = platform?.Value ?? new PlatformConfig();
    }

    // ------------------------------------------------------------------------------------------
    // Scan context
    // ------------------------------------------------------------------------------------------

    public sealed class ScanContext
    {
        public required WorkspaceEntity Workspace { get; init; }
        public required string Target { get; init; }          // "aws" or "localstack"
        public required string Region { get; init; }
        public required string CredentialSource { get; init; }
        public required AWSCredentials Credentials { get; init; }
        public string? ServiceUrl { get; init; }
        public required string StatePath { get; init; }
        public List<string> Errors { get; } = new();

        public string Describe() =>
            Target == "localstack"
                ? $"LocalStack ({ServiceUrl}), region {Region}"
                : $"AWS region {Region} using {CredentialSource}";

        public T Configure<T>(T config) where T : ClientConfig
        {
            if (ServiceUrl is not null)
            {
                config.ServiceURL = ServiceUrl;
                config.AuthenticationRegion = Region;
            }
            else
            {
                config.RegionEndpoint = RegionEndpoint.GetBySystemName(Region);
            }
            return config;
        }

        public IAmazonS3 S3() => new AmazonS3Client(Credentials, Configure(new AmazonS3Config { ForcePathStyle = ServiceUrl is not null }));
        public IAmazonDynamoDB Dynamo() => new AmazonDynamoDBClient(Credentials, Configure(new AmazonDynamoDBConfig()));
        public IAmazonEC2 Ec2() => new AmazonEC2Client(Credentials, Configure(new AmazonEC2Config()));
        public IAmazonIdentityManagementService Iam() => new AmazonIdentityManagementServiceClient(Credentials, Configure(new AmazonIdentityManagementServiceConfig()));
        public IAmazonSecurityTokenService Sts() => new AmazonSecurityTokenServiceClient(Credentials, Configure(new AmazonSecurityTokenServiceConfig()));
        public Amazon.CloudTrail.IAmazonCloudTrail CloudTrail() => new Amazon.CloudTrail.AmazonCloudTrailClient(Credentials, Configure(new Amazon.CloudTrail.AmazonCloudTrailConfig()));
    }

    /// <summary>AWS clients for a workspace: its own credentials and region, or LocalStack.</summary>
    public async Task<ScanContext?> CreateContextAsync(Guid workspaceId, string? target, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return null;

        var variables = _variableMerger is null
            ? Application.DTOs.ExecutionVariables.Empty
            : await ExecutionVariableResolver.ResolveAsync(_variableMerger, workspace, ct);
        string? Env(string key) => variables.Environment.GetValueOrDefault(key);
        string? Tf(string key) => variables.Terraform.GetValueOrDefault(key);

        var accessKey = Env("AWS_ACCESS_KEY_ID") ?? Tf("access_key");
        var secretKey = Env("AWS_SECRET_ACCESS_KEY") ?? Tf("secret_key");
        var sessionToken = Env("AWS_SESSION_TOKEN") ?? Tf("session_token");
        var hasCredentials = !string.IsNullOrWhiteSpace(accessKey) && !string.IsNullOrWhiteSpace(secretKey);

        var localStackEnabled = _platform.FeatureFlags.EnableLocalstack;
        var resolvedTarget = (target ?? "").Trim().ToLowerInvariant() switch
        {
            "localstack" when localStackEnabled => "localstack",
            "aws" => "aws",
            _ => hasCredentials || !localStackEnabled ? "aws" : "localstack",
        };

        var root = TerraformWorkingDirectory.Root(_platform.Execution);
        if (resolvedTarget == "localstack")
        {
            var localDir = TerraformWorkingDirectory.PathFor(root, workspace.Id, Guid.Empty, localStack: true);
            return new ScanContext
            {
                Workspace = workspace,
                Target = "localstack",
                Region = _platform.LocalStack.Region,
                CredentialSource = "LocalStack test credentials",
                Credentials = new BasicAWSCredentials("test", "test"),
                ServiceUrl = _platform.LocalStack.Endpoint,
                StatePath = Path.Combine(localDir, "terraform.tfstate"),
            };
        }

        var region = Env("AWS_REGION") ?? Env("AWS_DEFAULT_REGION") ?? Tf("region") ?? Tf("account_region")
                     ?? ReadProviderRegion(workspace.TerraformDirectoryPath) ?? "us-east-1";
        AWSCredentials credentials;
        string source;
        if (hasCredentials)
        {
            credentials = string.IsNullOrWhiteSpace(sessionToken)
                ? new BasicAWSCredentials(accessKey, secretKey)
                : new SessionAWSCredentials(accessKey, secretKey, sessionToken);
            source = "the workspace's AWS credentials";
        }
        else
        {
            credentials = FallbackCredentialsFactory.GetCredentials();
            source = "the server's default AWS credentials (the workspace has none)";
        }

        // State is synced back to the workspace folder after applies, so that is the reference.
        var statePath = Path.Combine(workspace.TerraformDirectoryPath, "terraform.tfstate");
        if (!File.Exists(statePath))
            statePath = Path.Combine(TerraformWorkingDirectory.PathFor(root, workspace.Id, Guid.Empty, false), "terraform.tfstate");

        return new ScanContext
        {
            Workspace = workspace,
            Target = "aws",
            Region = region,
            CredentialSource = source,
            Credentials = credentials,
            StatePath = statePath,
        };
    }

    public async Task<string?> DescribeAccountAsync(ScanContext ctx, CancellationToken ct)
    {
        try
        {
            using var sts = ctx.Sts();
            var identity = await sts.GetCallerIdentityAsync(new GetCallerIdentityRequest(), ct);
            return identity.Account;
        }
        catch (Exception ex)
        {
            ctx.Errors.Add($"Could not authenticate to {ctx.Describe()}: {ex.Message}");
            return null;
        }
    }

    private async Task Try(ScanContext ctx, string what, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AWS scan step failed: {Step}", what);
            ctx.Errors.Add($"{what}: {ex.Message}");
        }
    }

    private static string StatusOf(ScanContext ctx, bool anySucceeded) =>
        ctx.Errors.Count == 0 ? "success" : anySucceeded ? "partial" : "error";

    // ------------------------------------------------------------------------------------------
    // Live resources vs state
    // ------------------------------------------------------------------------------------------

    public async Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, CancellationToken ct = default) =>
        await ScanLiveResourcesAsync(workspaceId, null, ct);

    public async Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, string? target, CancellationToken ct = default)
    {
        var ctx = await CreateContextAsync(workspaceId, target, ct);
        if (ctx is null) return new LiveResourceReport("error", [], [], "Workspace not found");
        var (report, _) = await ScanLiveAsync(ctx, ct);
        return report;
    }

    private async Task<(LiveResourceReport Report, List<StateResourceInfo> State)> ScanLiveAsync(ScanContext ctx, CancellationToken ct)
    {
        var account = await DescribeAccountAsync(ctx, ct);
        var stateResources = await LoadStateResourcesAsync(ctx.StatePath, ctx, ct);
        var live = new List<LiveResource>();
        var unmanaged = new List<OrphanedResource>();
        var steps = 0;

        bool InState(string type, params string?[] ids) =>
            stateResources.Any(s => s.Type == type && ids.Any(id => id is not null && (s.Id == id || s.Arn == id)));
        void Add(string type, string id, string name, string region, string status, Dictionary<string, string> tags, string? arn = null)
        {
            var inState = InState(type, id, arn, name);
            live.Add(new LiveResource(type, id, name, region, status, tags, inState));
            if (!inState) unmanaged.Add(new OrphanedResource(type, id, name, "Not in this workspace's Terraform state"));
        }

        await Try(ctx, "List S3 buckets", async () =>
        {
            using var s3 = ctx.S3();
            string? token = null;
            do
            {
                var page = await s3.ListBucketsAsync(new ListBucketsRequest { ContinuationToken = token, BucketRegion = ctx.Target == "aws" ? ctx.Region : null }, ct);
                foreach (var b in page.Buckets ?? []) Add("aws_s3_bucket", b.BucketName, b.BucketName, ctx.Region, "active", new());
                token = page.ContinuationToken;
            } while (!string.IsNullOrEmpty(token));
            steps++;
        });

        await Try(ctx, "List DynamoDB tables", async () =>
        {
            using var dynamo = ctx.Dynamo();
            string? start = null;
            do
            {
                var page = await dynamo.ListTablesAsync(new ListTablesRequest { ExclusiveStartTableName = start }, ct);
                foreach (var t in page.TableNames ?? []) Add("aws_dynamodb_table", t, t, ctx.Region, "active", new());
                start = page.LastEvaluatedTableName;
            } while (!string.IsNullOrEmpty(start));
            steps++;
        });

        await Try(ctx, "List EC2 instances", async () =>
        {
            using var ec2 = ctx.Ec2();
            string? next = null;
            do
            {
                var page = await ec2.DescribeInstancesAsync(new DescribeInstancesRequest { NextToken = next }, ct);
                foreach (var inst in (page.Reservations ?? []).SelectMany(r => r.Instances ?? []))
                {
                    if (inst.State?.Name == InstanceStateName.Terminated) continue;
                    var tags = (inst.Tags ?? []).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First().Value);
                    var name = tags.GetValueOrDefault("Name") ?? inst.InstanceId;
                    Add("aws_instance", inst.InstanceId, name, inst.Placement?.AvailabilityZone ?? ctx.Region, inst.State?.Name?.Value ?? "unknown", tags);
                }
                next = page.NextToken;
            } while (!string.IsNullOrEmpty(next));
            steps++;
        });

        await Try(ctx, "List IAM roles", async () =>
        {
            using var iam = ctx.Iam();
            foreach (var role in await ListRolesAsync(iam, ct))
                Add("aws_iam_role", role.RoleName, role.RoleName, "global", "active", new(), role.Arn);
            steps++;
        });

        var where = ctx.Describe() + (account is null ? "" : $", account {account}");
        var summary = $"Scanned {live.Count} live resources in {where}. {unmanaged.Count} are not in this workspace's state " +
                      $"(they may belong to other workspaces or be unmanaged).";
        if (ctx.Errors.Count > 0) summary += " Errors: " + string.Join(" | ", ctx.Errors);
        return (new LiveResourceReport(StatusOf(ctx, steps > 0), live, unmanaged, summary), stateResources);
    }

    public async Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, CancellationToken ct = default) =>
        await CompareStateWithLiveAsync(workspaceId, null, ct);

    public async Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, string? target, CancellationToken ct = default)
    {
        var ctx = await CreateContextAsync(workspaceId, target, ct);
        if (ctx is null) return new StateDriftReport("error", 0, 0, 0, 0, 0, 0, [], ["Workspace not found"], []);

        var (liveReport, stateResources) = await ScanLiveAsync(ctx, ct);
        var matched = 0;
        var missing = new List<string>();
        var drifted = new List<LiveDriftedResource>();
        var scannedTypes = new HashSet<string> { "aws_s3_bucket", "aws_dynamodb_table", "aws_instance", "aws_iam_role" };

        using var s3 = ctx.S3();
        foreach (var sr in stateResources.Where(s => scannedTypes.Contains(s.Type)))
        {
            var live = liveReport.Resources.FirstOrDefault(l => l.ResourceType == sr.Type &&
                (l.ResourceId == sr.Id || (sr.Arn is not null && l.ResourceId == sr.Arn) || l.Name == sr.Id));
            if (live is null)
            {
                missing.Add($"{sr.Address} (id: {sr.Id})");
                continue;
            }

            var drifts = new List<PropertyDrift>();
            if (sr.Type == "aws_s3_bucket" && sr.Attributes.TryGetValue("versioning_enabled", out var expected))
            {
                await Try(ctx, $"Read versioning of {sr.Id}", async () =>
                {
                    var versioning = await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = sr.Id }, ct);
                    var actual = versioning.VersioningConfig?.Status == VersionStatus.Enabled ? "true" : "false";
                    if (expected != actual) drifts.Add(new PropertyDrift("versioning", expected, actual));
                });
            }
            if (sr.Type == "aws_instance" && sr.Attributes.TryGetValue("instance_state", out var expectedState) &&
                !string.Equals(expectedState, live.Status, StringComparison.OrdinalIgnoreCase))
            {
                drifts.Add(new PropertyDrift("instance_state", expectedState, live.Status));
            }

            if (drifts.Count > 0) drifted.Add(new LiveDriftedResource(sr.Address, sr.Type, sr.Id, drifts));
            else matched++;
        }

        if (ctx.Errors.Count > 0) missing.Add("Scan errors: " + string.Join(" | ", ctx.Errors));
        return new StateDriftReport(liveReport.Status,
            stateResources.Count, liveReport.Resources.Count,
            matched, drifted.Count, missing.Count(m => !m.StartsWith("Scan errors:")), liveReport.OrphanedResources.Count,
            drifted, missing, liveReport.OrphanedResources);
    }

    // ------------------------------------------------------------------------------------------
    // Security audit
    // ------------------------------------------------------------------------------------------

    public async Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, CancellationToken ct = default) =>
        await RunSecurityAuditAsync(workspaceId, null, ct);

    public async Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, string? target, CancellationToken ct = default)
    {
        var ctx = await CreateContextAsync(workspaceId, target, ct);
        if (ctx is null) return new SecurityAuditReport("error", "unknown", [], new(0, 0, 0, 0, 0));
        await DescribeAccountAsync(ctx, ct);

        var findings = new List<SecurityFinding>();
        var passed = 0;
        var steps = 0;

        await Try(ctx, "S3 security checks", async () =>
        {
            using var s3 = ctx.S3();
            var buckets = new List<S3Bucket>();
            string? token = null;
            do
            {
                var page = await s3.ListBucketsAsync(new ListBucketsRequest { ContinuationToken = token }, ct);
                buckets.AddRange(page.Buckets ?? []);
                token = page.ContinuationToken;
            } while (!string.IsNullOrEmpty(token));

            foreach (var bucket in buckets)
            {
                await Try(ctx, $"ACL of {bucket.BucketName}", async () =>
                {
                    var acl = await s3.GetBucketAclAsync(new GetBucketAclRequest { BucketName = bucket.BucketName }, ct);
                    var publicGrant = (acl.Grants ?? []).Any(g =>
                        g.Grantee?.URI?.Contains("AllUsers") == true || g.Grantee?.URI?.Contains("AuthenticatedUsers") == true);
                    if (publicGrant)
                        findings.Add(new SecurityFinding("high", "Public Access", $"s3://{bucket.BucketName}", "Bucket has public ACL grants", "Remove public grants and enable Block Public Access", "CIS 2.1.5"));
                    else passed++;
                });

                try
                {
                    await s3.GetBucketEncryptionAsync(new GetBucketEncryptionRequest { BucketName = bucket.BucketName }, ct);
                    passed++;
                }
                catch (AmazonS3Exception ex) when (ex.ErrorCode == "ServerSideEncryptionConfigurationNotFoundError")
                {
                    findings.Add(new SecurityFinding("medium", "Encryption", $"s3://{bucket.BucketName}", "No default encryption configured", "Enable SSE-S3 or SSE-KMS default encryption", "CIS 2.1.1"));
                }
            }
            steps++;
        });

        await Try(ctx, "IAM security checks", async () =>
        {
            using var iam = ctx.Iam();
            foreach (var role in await ListRolesAsync(iam, ct))
            {
                if (role.Path?.StartsWith("/aws-service-role/") == true) continue;
                var attached = await iam.ListAttachedRolePoliciesAsync(new ListAttachedRolePoliciesRequest { RoleName = role.RoleName }, ct);
                if ((attached.AttachedPolicies ?? []).Any(p => p.PolicyArn.EndsWith(":policy/AdministratorAccess", StringComparison.Ordinal)))
                    findings.Add(new SecurityFinding("critical", "IAM", role.RoleName, "Role has the AdministratorAccess policy attached", "Apply least privilege: replace with specific service policies", "CIS 1.16"));
                else passed++;

                // IAM returns the trust policy URL-encoded.
                var trust = role.AssumeRolePolicyDocument is null ? null : WebUtility.UrlDecode(role.AssumeRolePolicyDocument);
                if (trust is not null && TrustPolicyAllowsAnyPrincipal(trust))
                    findings.Add(new SecurityFinding("high", "IAM", role.RoleName, "Trust policy allows any principal (*)", "Restrict the trust policy to specific accounts or services", "CIS 1.20"));
            }
            steps++;
        });

        await Try(ctx, "Security group checks", async () =>
        {
            using var ec2 = ctx.Ec2();
            string? next = null;
            do
            {
                var page = await ec2.DescribeSecurityGroupsAsync(new DescribeSecurityGroupsRequest { NextToken = next }, ct);
                foreach (var sg in page.SecurityGroups ?? [])
                foreach (var rule in sg.IpPermissions ?? [])
                {
                    var openV4 = (rule.Ipv4Ranges ?? []).Any(r => r.CidrIp == "0.0.0.0/0");
                    var openV6 = (rule.Ipv6Ranges ?? []).Any(r => r.CidrIpv6 == "::/0");
                    var allTraffic = rule.IpProtocol == "-1";
                    var webOnly = !allTraffic && (rule.FromPort == 80 || rule.FromPort == 443) && rule.FromPort == rule.ToPort;
                    if ((openV4 || openV6) && !webOnly)
                    {
                        var ports = allTraffic ? "all ports" : rule.FromPort == rule.ToPort ? $"port {rule.FromPort}" : $"ports {rule.FromPort}-{rule.ToPort}";
                        var severity = allTraffic || rule.FromPort is 22 or 3389 || (rule.FromPort <= 22 && rule.ToPort >= 22) ? "high" : "medium";
                        findings.Add(new SecurityFinding(severity, "Network", $"{sg.GroupId} ({sg.GroupName})",
                            $"Ingress open to the internet ({(openV4 ? "0.0.0.0/0" : "::/0")}) on {ports}", "Restrict the source CIDR to known addresses", "CIS 5.2"));
                    }
                    else passed++;
                }
                next = page.NextToken;
            } while (!string.IsNullOrEmpty(next));
            steps++;
        });

        var risk = findings.Any(f => f.Severity == "critical") ? "critical"
            : findings.Any(f => f.Severity == "high") ? "high"
            : findings.Any(f => f.Severity == "medium") ? "medium" : "low";
        if (ctx.Errors.Count > 0)
            findings.Add(new SecurityFinding("low", "Scan", ctx.Describe(), "Part of the audit could not run: " + string.Join(" | ", ctx.Errors), "Check the workspace's AWS credentials and permissions", null));

        var summary = new SecuritySummary(
            findings.Count(f => f.Severity == "critical"),
            findings.Count(f => f.Severity == "high"),
            findings.Count(f => f.Severity == "medium"),
            findings.Count(f => f.Severity == "low"),
            passed);
        return new SecurityAuditReport(StatusOf(ctx, steps > 0), risk, findings, summary);
    }

    internal static bool TrustPolicyAllowsAnyPrincipal(string policyJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(policyJson);
            if (!doc.RootElement.TryGetProperty("Statement", out var statements)) return false;
            var list = statements.ValueKind == JsonValueKind.Array ? statements.EnumerateArray().ToList() : new List<JsonElement> { statements };
            foreach (var st in list)
            {
                if (st.TryGetProperty("Effect", out var effect) && effect.GetString() != "Allow") continue;
                if (!st.TryGetProperty("Principal", out var principal)) continue;
                if (principal.ValueKind == JsonValueKind.String && principal.GetString() == "*") return true;
                if (principal.ValueKind == JsonValueKind.Object && principal.TryGetProperty("AWS", out var aws))
                {
                    if (aws.ValueKind == JsonValueKind.String && aws.GetString() == "*") return true;
                    if (aws.ValueKind == JsonValueKind.Array && aws.EnumerateArray().Any(a => a.GetString() == "*")) return true;
                }
            }
        }
        catch (JsonException) { }
        return false;
    }

    // ------------------------------------------------------------------------------------------
    // Cost scan
    // ------------------------------------------------------------------------------------------

    public async Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, CancellationToken ct = default) =>
        await ScanCostOptimizationsAsync(workspaceId, null, ct);

    public async Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, string? target, CancellationToken ct = default)
    {
        var ctx = await CreateContextAsync(workspaceId, target, ct);
        if (ctx is null) return new CostScanReport("error", 0, [], 0);
        await DescribeAccountAsync(ctx, ct);

        var findings = new List<CostFinding>();
        decimal totalCost = 0;
        decimal savings = 0;
        var steps = 0;

        await Try(ctx, "EC2 cost checks", async () =>
        {
            using var ec2 = ctx.Ec2();
            var instances = new List<Instance>();
            string? next = null;
            do
            {
                var page = await ec2.DescribeInstancesAsync(new DescribeInstancesRequest { NextToken = next }, ct);
                instances.AddRange((page.Reservations ?? []).SelectMany(r => r.Instances ?? []));
                next = page.NextToken;
            } while (!string.IsNullOrEmpty(next));

            foreach (var inst in instances)
            {
                var name = (inst.Tags ?? []).FirstOrDefault(t => t.Key == "Name")?.Value ?? inst.InstanceId;
                var type = inst.InstanceType?.Value ?? "unknown";
                if (inst.State?.Name == InstanceStateName.Running)
                {
                    var monthlyCost = EstimateEc2MonthlyCost(type);
                    totalCost += monthlyCost;
                    if (type.Contains("xlarge"))
                    {
                        var optimized = monthlyCost * 0.5m;
                        findings.Add(new CostFinding(name, "aws_instance", "Potentially oversized instance", $"Check utilisation and consider a smaller type than {type}", monthlyCost, optimized));
                        savings += monthlyCost - optimized;
                    }
                }
                else if (inst.State?.Name == InstanceStateName.Stopped)
                {
                    findings.Add(new CostFinding(name, "aws_instance", "Stopped instance still incurring EBS costs", "Terminate it, or snapshot and delete the volumes if unused", 10m, 0m));
                    savings += 10m;
                }
            }

            string? volNext = null;
            do
            {
                var page = await ec2.DescribeVolumesAsync(new DescribeVolumesRequest { NextToken = volNext }, ct);
                foreach (var vol in (page.Volumes ?? []).Where(v => v.State == VolumeState.Available))
                {
                    var monthlyCost = (vol.Size ?? 0) * 0.10m; // ~USD 0.10/GB-month for gp2
                    totalCost += monthlyCost;
                    findings.Add(new CostFinding(vol.VolumeId, "aws_ebs_volume", "Unattached EBS volume", "Delete or snapshot if not needed", monthlyCost, 0));
                    savings += monthlyCost;
                }
                volNext = page.NextToken;
            } while (!string.IsNullOrEmpty(volNext));
            steps++;
        });

        await Try(ctx, "S3 lifecycle checks", async () =>
        {
            using var s3 = ctx.S3();
            var page = await s3.ListBucketsAsync(new ListBucketsRequest(), ct);
            foreach (var bucket in page.Buckets ?? [])
            {
                try
                {
                    await s3.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket.BucketName }, ct);
                }
                catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchLifecycleConfiguration")
                {
                    findings.Add(new CostFinding(bucket.BucketName, "aws_s3_bucket", "No lifecycle policy configured", "Add lifecycle rules to move old objects to cheaper storage classes", 5m, 2m));
                    savings += 3m;
                }
            }
            steps++;
        });

        if (ctx.Errors.Count > 0)
            findings.Add(new CostFinding(ctx.Describe(), "scan", "Part of the cost scan could not run: " + string.Join(" | ", ctx.Errors), "Check the workspace's AWS credentials and permissions", 0, 0));
        return new CostScanReport(StatusOf(ctx, steps > 0), totalCost, findings, savings);
    }

    // ------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------

    private static async Task<List<Role>> ListRolesAsync(IAmazonIdentityManagementService iam, CancellationToken ct)
    {
        var roles = new List<Role>();
        string? marker = null;
        do
        {
            var page = await iam.ListRolesAsync(new ListRolesRequest { Marker = marker }, ct);
            roles.AddRange(page.Roles ?? []);
            marker = page.IsTruncated == true ? page.Marker : null;
        } while (marker is not null);
        return roles;
    }

    private static string? ReadProviderRegion(string dir)
    {
        try
        {
            foreach (var tf in Directory.GetFiles(dir, "*.tf"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(tf),
                    @"provider\s+""aws""\s*\{[^}]*?\bregion\s*=\s*""(?<r>[a-z0-9-]+)""", System.Text.RegularExpressions.RegexOptions.Singleline);
                if (m.Success) return m.Groups["r"].Value;
            }
        }
        catch { /* best effort */ }
        return null;
    }

    private async Task<List<StateResourceInfo>> LoadStateResourcesAsync(string statePath, ScanContext ctx, CancellationToken ct)
    {
        var results = new List<StateResourceInfo>();
        if (!File.Exists(statePath))
        {
            ctx.Errors.Add($"No Terraform state found at {statePath}; every live resource will show as not in state.");
            return results;
        }

        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(statePath, ct));
            if (!doc.RootElement.TryGetProperty("resources", out var resources)) return results;
            foreach (var r in resources.EnumerateArray())
            {
                if (r.TryGetProperty("mode", out var mode) && mode.GetString() != "managed") continue;
                var type = r.GetProperty("type").GetString() ?? "";
                var name = r.GetProperty("name").GetString() ?? "";
                var module = r.TryGetProperty("module", out var mod) ? mod.GetString() : null;
                if (!r.TryGetProperty("instances", out var instances)) continue;
                foreach (var inst in instances.EnumerateArray())
                {
                    if (!inst.TryGetProperty("attributes", out var attrObj)) continue;
                    var id = attrObj.TryGetProperty("id", out var idProp) ? idProp.ToString() : "";
                    if (type == "aws_s3_bucket" && attrObj.TryGetProperty("bucket", out var bkt)) id = bkt.GetString() ?? id;
                    if (type == "aws_iam_role" && attrObj.TryGetProperty("name", out var roleName)) id = roleName.GetString() ?? id;
                    var arn = attrObj.TryGetProperty("arn", out var arnProp) ? arnProp.GetString() : null;
                    var attrs = new Dictionary<string, string> { ["id"] = id };
                    if (attrObj.TryGetProperty("versioning", out var ver) && ver.ValueKind == JsonValueKind.Array && ver.GetArrayLength() > 0
                        && ver[0].TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        attrs["versioning_enabled"] = en.GetBoolean() ? "true" : "false";
                    if (attrObj.TryGetProperty("instance_state", out var st) && st.ValueKind == JsonValueKind.String)
                        attrs["instance_state"] = st.GetString()!;
                    if (type == "aws_s3_bucket_versioning")
                    {
                        if (attrObj.TryGetProperty("bucket", out var vb) && vb.ValueKind == JsonValueKind.String)
                            attrs["bucket"] = vb.GetString()!;
                        if (attrObj.TryGetProperty("versioning_configuration", out var vc) && vc.ValueKind == JsonValueKind.Array &&
                            vc.GetArrayLength() > 0 && vc[0].TryGetProperty("status", out var vs) && vs.ValueKind == JsonValueKind.String)
                            attrs["versioning_status"] = vs.GetString()!;
                    }
                    var indexKey = inst.TryGetProperty("index_key", out var ik) ? $"[{ik}]" : "";
                    var address = (module is null ? "" : module + ".") + $"{type}.{name}{indexKey}";
                    results.Add(new StateResourceInfo(type, name, id, arn, address, attrs));
                }
            }
        }
        catch (JsonException ex)
        {
            ctx.Errors.Add($"The state file could not be parsed: {ex.Message}");
        }

        ApplySeparateVersioningResources(results);
        return results;
    }

    /// <summary>
    /// Since AWS provider v4, bucket versioning is managed by a separate <c>aws_s3_bucket_versioning</c>
    /// resource and the bucket's own <c>versioning</c> attribute in state is not updated when it applies.
    /// When such a resource exists, its status is the expected value (otherwise every versioned bucket
    /// would be reported as drifted).
    /// </summary>
    private static void ApplySeparateVersioningResources(List<StateResourceInfo> resources)
    {
        foreach (var versioning in resources.Where(r => r.Type == "aws_s3_bucket_versioning"))
        {
            if (!versioning.Attributes.TryGetValue("bucket", out var bucket) ||
                !versioning.Attributes.TryGetValue("versioning_status", out var status))
                continue;
            foreach (var b in resources.Where(r => r.Type == "aws_s3_bucket" && r.Id == bucket))
                b.Attributes["versioning_enabled"] = status.Equals("Enabled", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
        }
    }

    private static decimal EstimateEc2MonthlyCost(string instanceType) => instanceType switch
    {
        "t2.micro" or "t3.micro" => 8.5m,
        "t2.small" or "t3.small" => 17m,
        "t2.medium" or "t3.medium" => 34m,
        "t2.large" or "t3.large" => 67m,
        "t2.xlarge" or "t3.xlarge" => 134m,
        "m5.large" => 70m,
        "m5.xlarge" => 140m,
        "m5.2xlarge" => 280m,
        _ => 50m
    };

    private record StateResourceInfo(string Type, string Name, string Id, string? Arn, string Address, Dictionary<string, string> Attributes);
}

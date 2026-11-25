using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.EC2;
using Amazon.EC2.Model;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Aws;

public class AwsResourceScanner : IAwsResourceScanner
{
    private readonly AwsClientFactory _factory;
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly ILogger<AwsResourceScanner> _logger;

    public AwsResourceScanner(AwsClientFactory factory, IWorkspaceRepository workspaceRepo, ILogger<AwsResourceScanner> logger)
    {
        _factory = factory;
        _workspaceRepo = workspaceRepo;
        _logger = logger;
    }

    public async Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return new LiveResourceReport("error", [], [], "Workspace not found");

        var stateResources = await LoadStateResourcesAsync(workspace.Id, workspace.TerraformDirectoryPath);
        var liveResources = new List<LiveResource>();
        var orphaned = new List<OrphanedResource>();

        // Scan S3 buckets
        try
        {
            using var s3 = _factory.CreateS3Client();
            var buckets = await s3.ListBucketsAsync(ct);
            foreach (var b in buckets.Buckets)
            {
                var inState = stateResources.Any(s => s.Type == "aws_s3_bucket" && s.Id == b.BucketName);
                liveResources.Add(new LiveResource("aws_s3_bucket", b.BucketName, b.BucketName, "global", "active", new(), inState));
                if (!inState) orphaned.Add(new OrphanedResource("aws_s3_bucket", b.BucketName, b.BucketName, "Not in terraform state"));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to scan S3"); }

        // Scan DynamoDB tables
        try
        {
            using var dynamo = _factory.CreateDynamoDbClient();
            var tables = await dynamo.ListTablesAsync(ct);
            foreach (var t in tables.TableNames)
            {
                var inState = stateResources.Any(s => s.Type == "aws_dynamodb_table" && s.Id == t);
                liveResources.Add(new LiveResource("aws_dynamodb_table", t, t, "us-east-1", "active", new(), inState));
                if (!inState) orphaned.Add(new OrphanedResource("aws_dynamodb_table", t, t, "Not in terraform state"));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to scan DynamoDB"); }

        // Scan EC2 instances
        try
        {
            using var ec2 = _factory.CreateEc2Client();
            var instances = await ec2.DescribeInstancesAsync(new DescribeInstancesRequest(), ct);
            foreach (var reservation in instances.Reservations)
            foreach (var inst in reservation.Instances.Where(i => i.State.Name != InstanceStateName.Terminated))
            {
                var name = inst.Tags?.FirstOrDefault(t => t.Key == "Name")?.Value ?? inst.InstanceId;
                var tags = inst.Tags?.ToDictionary(t => t.Key, t => t.Value) ?? new();
                var inState = stateResources.Any(s => s.Type == "aws_instance" && s.Id == inst.InstanceId);
                liveResources.Add(new LiveResource("aws_instance", inst.InstanceId, name, inst.Placement?.AvailabilityZone ?? "", inst.State.Name.Value, tags, inState));
                if (!inState) orphaned.Add(new OrphanedResource("aws_instance", inst.InstanceId, name, "Not in terraform state"));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to scan EC2"); }

        // Scan IAM roles
        try
        {
            using var iam = _factory.CreateIamClient();
            var roles = await iam.ListRolesAsync(new ListRolesRequest(), ct);
            foreach (var role in roles.Roles.Where(r => !r.Path.StartsWith("/aws-service-role/")))
            {
                var inState = stateResources.Any(s => s.Type == "aws_iam_role" && (s.Id == role.RoleName || s.Id == role.Arn));
                liveResources.Add(new LiveResource("aws_iam_role", role.Arn, role.RoleName, "global", "active", new(), inState));
                if (!inState) orphaned.Add(new OrphanedResource("aws_iam_role", role.Arn, role.RoleName, "Not in terraform state"));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to scan IAM"); }

        return new LiveResourceReport("success", liveResources, orphaned,
            $"Scanned {liveResources.Count} live resources. {orphaned.Count} orphaned (not in state).");
    }

    public async Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return new StateDriftReport("error", 0, 0, 0, 0, 0, 0, [], [], []);

        var stateResources = await LoadStateResourcesAsync(workspace.Id, workspace.TerraformDirectoryPath);
        var liveReport = await ScanLiveResourcesAsync(workspaceId, ct);

        var matched = 0;
        var missing = new List<string>();
        var drifted = new List<LiveDriftedResource>();

        foreach (var sr in stateResources)
        {
            var live = liveReport.Resources.FirstOrDefault(l => l.ResourceType == sr.Type && l.ResourceId == sr.Id);
            if (live is null)
            {
                missing.Add($"{sr.Type}.{sr.Name} (id: {sr.Id})");
                continue;
            }

            // Check for property drift (S3 versioning as example)
            var drifts = new List<PropertyDrift>();
            if (sr.Type == "aws_s3_bucket" && sr.Attributes.TryGetValue("versioning_enabled", out var expected))
            {
                try
                {
                    using var s3 = _factory.CreateS3Client();
                    var versioning = await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = sr.Id }, ct);
                    var actual = versioning.VersioningConfig.Status == Amazon.S3.VersionStatus.Enabled ? "true" : "false";
                    if (expected != actual)
                        drifts.Add(new PropertyDrift("versioning", expected, actual));
                }
                catch { }
            }

            if (drifts.Count > 0)
                drifted.Add(new LiveDriftedResource($"{sr.Type}.{sr.Name}", sr.Type, sr.Id, drifts));
            else
                matched++;
        }

        return new StateDriftReport("success",
            stateResources.Count, liveReport.Resources.Count,
            matched, drifted.Count, missing.Count, liveReport.OrphanedResources.Count,
            drifted, missing, liveReport.OrphanedResources);
    }

    public async Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return new SecurityAuditReport("error", "unknown", [], new(0, 0, 0, 0, 0));

        var findings = new List<SecurityFinding>();
        var passed = 0;

        // Check S3 bucket public access
        try
        {
            using var s3 = _factory.CreateS3Client();
            var buckets = await s3.ListBucketsAsync(ct);
            foreach (var bucket in buckets.Buckets)
            {
                try
                {
                    var acl = await s3.GetACLAsync(bucket.BucketName, ct);
                    var publicGrants = acl.AccessControlList.Grants.Where(g =>
                        g.Grantee.URI?.Contains("AllUsers") == true || g.Grantee.URI?.Contains("AuthenticatedUsers") == true);
                    if (publicGrants.Any())
                        findings.Add(new SecurityFinding("high", "Public Access", $"s3://{bucket.BucketName}", "Bucket has public ACL grants", "Remove public grants and enable Block Public Access", "CIS 2.1.1"));
                    else
                        passed++;
                }
                catch { passed++; }

                // Check encryption
                try
                {
                    await s3.GetBucketEncryptionAsync(new GetBucketEncryptionRequest { BucketName = bucket.BucketName }, ct);
                    passed++;
                }
                catch (Amazon.S3.AmazonS3Exception ex) when (ex.ErrorCode == "ServerSideEncryptionConfigurationNotFoundError")
                {
                    findings.Add(new SecurityFinding("medium", "Encryption", $"s3://{bucket.BucketName}", "No default encryption configured", "Enable SSE-S3 or SSE-KMS default encryption", "CIS 2.1.2"));
                }
                catch { }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed S3 security scan"); }

        // Check IAM policies for overly permissive access
        try
        {
            using var iam = _factory.CreateIamClient();
            var roles = await iam.ListRolesAsync(new ListRolesRequest(), ct);
            foreach (var role in roles.Roles.Where(r => !r.Path.StartsWith("/aws-service-role/")))
            {
                var policies = await iam.ListAttachedRolePoliciesAsync(new ListAttachedRolePoliciesRequest { RoleName = role.RoleName }, ct);
                var hasAdmin = policies.AttachedPolicies.Any(p => p.PolicyArn.Contains("AdministratorAccess"));
                if (hasAdmin)
                    findings.Add(new SecurityFinding("critical", "IAM", role.RoleName, "Role has AdministratorAccess policy attached", "Apply least-privilege: replace with specific service policies", "CIS 1.16"));
                else
                    passed++;

                // Check assume role policy for wildcard principals
                if (role.AssumeRolePolicyDocument?.Contains("\"*\"") == true)
                    findings.Add(new SecurityFinding("high", "IAM", role.RoleName, "Trust policy allows any principal (*)", "Restrict to specific accounts/services", "CIS 1.20"));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed IAM security scan"); }

        // Check EC2 security groups for 0.0.0.0/0
        try
        {
            using var ec2 = _factory.CreateEc2Client();
            var sgs = await ec2.DescribeSecurityGroupsAsync(new DescribeSecurityGroupsRequest(), ct);
            foreach (var sg in sgs.SecurityGroups)
            foreach (var rule in sg.IpPermissions)
            {
                if (rule.Ipv4Ranges.Any(r => r.CidrIp == "0.0.0.0/0") && rule.FromPort != 443 && rule.FromPort != 80)
                    findings.Add(new SecurityFinding("high", "Network", $"{sg.GroupId} ({sg.GroupName})", $"Ingress open to 0.0.0.0/0 on port {rule.FromPort}", "Restrict source CIDR to known IPs", "CIS 5.2"));
                else
                    passed++;
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed EC2 security scan"); }

        var risk = findings.Any(f => f.Severity == "critical") ? "critical"
            : findings.Any(f => f.Severity == "high") ? "high"
            : findings.Any(f => f.Severity == "medium") ? "medium" : "low";

        var summary = new SecuritySummary(
            findings.Count(f => f.Severity == "critical"),
            findings.Count(f => f.Severity == "high"),
            findings.Count(f => f.Severity == "medium"),
            findings.Count(f => f.Severity == "low"),
            passed);

        return new SecurityAuditReport("success", risk, findings, summary);
    }

    public async Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return new CostScanReport("error", 0, [], 0);

        var findings = new List<CostFinding>();
        decimal totalCost = 0;
        decimal savings = 0;

        // Check for idle/underutilized EC2 instances
        try
        {
            using var ec2 = _factory.CreateEc2Client();
            var instances = await ec2.DescribeInstancesAsync(new DescribeInstancesRequest(), ct);
            foreach (var res in instances.Reservations)
            foreach (var inst in res.Instances.Where(i => i.State.Name == InstanceStateName.Running))
            {
                var name = inst.Tags?.FirstOrDefault(t => t.Key == "Name")?.Value ?? inst.InstanceId;
                var monthlyCost = EstimateEc2MonthlyCost(inst.InstanceType.Value);
                totalCost += monthlyCost;

                // Flag large instances that might be oversized
                if (inst.InstanceType.Value.Contains("xlarge") || inst.InstanceType.Value.Contains("2xlarge"))
                {
                    var optimized = monthlyCost * 0.5m;
                    findings.Add(new CostFinding(name, "aws_instance", "Potentially oversized instance", $"Consider rightsizing from {inst.InstanceType.Value}", monthlyCost, optimized));
                    savings += monthlyCost - optimized;
                }
            }

            // Check for stopped instances with EBS volumes
            foreach (var res in instances.Reservations)
            foreach (var inst in res.Instances.Where(i => i.State.Name == InstanceStateName.Stopped))
            {
                var name = inst.Tags?.FirstOrDefault(t => t.Key == "Name")?.Value ?? inst.InstanceId;
                findings.Add(new CostFinding(name, "aws_instance", "Stopped instance still incurring EBS costs", "Terminate or snapshot and delete if unused", 10m, 0m));
                savings += 10m;
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed EC2 cost scan"); }

        // Check for unattached EBS volumes
        try
        {
            using var ec2 = _factory.CreateEc2Client();
            var volumes = await ec2.DescribeVolumesAsync(new DescribeVolumesRequest(), ct);
            foreach (var vol in volumes.Volumes.Where(v => v.State == VolumeState.Available))
            {
                var monthlyCost = (vol.Size ?? 0) * 0.10m; // ~$0.10/GB/month for gp2
                totalCost += monthlyCost;
                findings.Add(new CostFinding(vol.VolumeId, "aws_ebs_volume", "Unattached EBS volume", "Delete or snapshot if not needed", monthlyCost, 0));
                savings += monthlyCost;
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed EBS cost scan"); }

        // Check S3 buckets without lifecycle rules
        try
        {
            using var s3 = _factory.CreateS3Client();
            var buckets = await s3.ListBucketsAsync(ct);
            foreach (var bucket in buckets.Buckets)
            {
                try
                {
                    await s3.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket.BucketName }, ct);
                }
                catch (Amazon.S3.AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchLifecycleConfiguration")
                {
                    findings.Add(new CostFinding(bucket.BucketName, "aws_s3_bucket", "No lifecycle policy configured", "Add lifecycle rules to transition old objects to cheaper storage classes", 5m, 2m));
                    savings += 3m;
                }
                catch { }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed S3 cost scan"); }

        return new CostScanReport("success", totalCost, findings, savings);
    }

    // --- Helpers ---

    private async Task<List<StateResourceInfo>> LoadStateResourcesAsync(Guid workspaceId, string tfDir)
    {
        var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspaceId.ToString());
        var statePath = Path.Combine(isolatedDir, "terraform.tfstate");
        if (!File.Exists(statePath))
            statePath = Path.Combine(tfDir, "terraform.tfstate");
        if (!File.Exists(statePath))
            return [];

        var json = await File.ReadAllTextAsync(statePath);
        var results = new List<StateResourceInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("resources", out var resources)) return results;
            foreach (var r in resources.EnumerateArray())
            {
                var type = r.GetProperty("type").GetString() ?? "";
                var name = r.GetProperty("name").GetString() ?? "";
                if (!r.TryGetProperty("instances", out var instances)) continue;
                foreach (var inst in instances.EnumerateArray())
                {
                    var attrs = new Dictionary<string, string>();
                    if (inst.TryGetProperty("attributes", out var attrObj))
                    {
                        var id = attrObj.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? "" : "";
                        if (attrObj.TryGetProperty("bucket", out var bkt)) id = bkt.GetString() ?? id;
                        attrs["id"] = id;
                        if (attrObj.TryGetProperty("versioning", out var ver))
                        {
                            if (ver.ValueKind == JsonValueKind.Array && ver.GetArrayLength() > 0)
                            {
                                var first = ver[0];
                                if (first.TryGetProperty("enabled", out var en))
                                    attrs["versioning_enabled"] = en.GetBoolean().ToString().ToLower();
                            }
                        }
                        results.Add(new StateResourceInfo(type, name, id, attrs));
                    }
                }
            }
        }
        catch (JsonException ex) { _logger.LogWarning(ex, "Failed to parse state file"); }
        return results;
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

    private record StateResourceInfo(string Type, string Name, string Id, Dictionary<string, string> Attributes);
}

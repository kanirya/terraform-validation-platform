using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Models;
using TerraformValidation.Domain.Entities;
using AppCostEstimate = TerraformValidation.Application.DTOs.CostEstimate;
using AppEnvironmentConfig = TerraformValidation.Application.Configuration.EnvironmentConfig;

namespace TerraformValidation.Infrastructure.Analysis;

public class PolicyEngine : IPolicyEngine
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly IPolicySetRepository _policySetRepo;
    private readonly ILogger<PolicyEngine> _logger;

    public PolicyEngine(IPolicySetRepository policySetRepo, ILogger<PolicyEngine> logger)
    {
        _policySetRepo = policySetRepo;
        _logger = logger;
    }

    // -----------------------------------------------------------------------
    // New data-driven evaluation
    // -----------------------------------------------------------------------
    public async Task<PolicyEvaluationResult> EvaluateAsync(
        Guid runId, Guid? workspaceId, Guid organizationId,
        JsonDocument planJson, AppCostEstimate? costEstimate,
        CancellationToken ct = default)
    {
        var applicableSets = await _policySetRepo.GetApplicableForRunAsync(organizationId, workspaceId, ct);
        return EvaluatePolicySets(applicableSets, planJson, costEstimate);
    }

    public async Task<PolicyEvaluationResult> DryRunAsync(
        Guid policySetId, JsonDocument planJson, AppCostEstimate? costEstimate,
        CancellationToken ct = default)
    {
        var policySet = await _policySetRepo.GetByIdAsync(policySetId, ct);
        if (policySet is null)
            return new PolicyEvaluationResult("passed", new List<PolicyRuleEvaluation>(), 0, 0, 0, 0, 0);

        return EvaluatePolicySets(new List<PolicySet> { policySet }, planJson, costEstimate);
    }

    private PolicyEvaluationResult EvaluatePolicySets(
        List<PolicySet> policySets, JsonDocument planJson, AppCostEstimate? costEstimate)
    {
        var ruleEvaluations = new List<PolicyRuleEvaluation>();

        foreach (var policySet in policySets)
        {
            foreach (var rule in policySet.Rules.OrderBy(r => r.SortOrder))
            {
                var violations = EvaluateCondition(rule.ConditionType, rule.ConditionParams, planJson, costEstimate);

                if (violations.Count == 0)
                {
                    ruleEvaluations.Add(new PolicyRuleEvaluation(
                        policySet.Id, policySet.Name, rule.Id, rule.Name,
                        rule.ConditionType, rule.Severity.ToString(),
                        true, null, null));
                }
                else
                {
                    foreach (var (resource, description) in violations)
                    {
                        ruleEvaluations.Add(new PolicyRuleEvaluation(
                            policySet.Id, policySet.Name, rule.Id, rule.Name,
                            rule.ConditionType, rule.Severity.ToString(),
                            false, resource, description));
                    }
                }
            }
        }

        var passed = ruleEvaluations.Count(r => r.Passed);
        var failedAdvisory = ruleEvaluations.Count(r => !r.Passed && r.Severity == "Advisory");
        var failedSoft = ruleEvaluations.Count(r => !r.Passed && r.Severity == "SoftMandatory");
        var failedHard = ruleEvaluations.Count(r => !r.Passed && r.Severity == "HardMandatory");

        var overallStatus = failedHard > 0 ? "hard_mandatory_failed"
            : failedSoft > 0 ? "soft_mandatory_failed"
            : failedAdvisory > 0 ? "advisory_failed"
            : "passed";

        return new PolicyEvaluationResult(
            overallStatus, ruleEvaluations, ruleEvaluations.Count,
            passed, failedAdvisory, failedSoft, failedHard);
    }

    // -----------------------------------------------------------------------
    // Condition evaluator dispatcher
    // -----------------------------------------------------------------------
    private List<(string Resource, string Description)> EvaluateCondition(
        string conditionType, string conditionParams,
        JsonDocument planJson, AppCostEstimate? costEstimate)
    {
        try
        {
            return conditionType switch
            {
                "resource_count_limit" => EvaluateResourceCountLimit(conditionParams, planJson),
                "resource_type_blocked" => EvaluateResourceTypeBlocked(conditionParams, planJson),
                "resource_type_required_tags" => EvaluateResourceTypeRequiredTags(conditionParams, planJson),
                "cost_limit" => EvaluateCostLimit(conditionParams, costEstimate),
                "attribute_check" => EvaluateAttributeCheck(conditionParams, planJson),
                "region_restriction" => EvaluateRegionRestriction(conditionParams, planJson),
                _ => LogAndSkipUnknownCondition(conditionType)
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error evaluating condition type {ConditionType}", conditionType);
            return new List<(string, string)>();
        }
    }

    private List<(string, string)> LogAndSkipUnknownCondition(string conditionType)
    {
        _logger.LogWarning("Unknown condition type: {ConditionType}, skipping rule", conditionType);
        return new List<(string, string)>();
    }

    // -----------------------------------------------------------------------
    // ResourceCountLimitEvaluator
    // -----------------------------------------------------------------------
    private static List<(string, string)> EvaluateResourceCountLimit(string conditionParams, JsonDocument planJson)
    {
        var violations = new List<(string, string)>();
        var paramsDoc = JsonDocument.Parse(conditionParams);
        var maxCount = paramsDoc.RootElement.GetProperty("maxCount").GetInt32();

        var count = 0;
        if (planJson.RootElement.TryGetProperty("resource_changes", out var resourceChanges))
        {
            foreach (var rc in resourceChanges.EnumerateArray())
            {
                if (!rc.TryGetProperty("change", out var change)) continue;
                if (!change.TryGetProperty("actions", out var actions)) continue;
                foreach (var action in actions.EnumerateArray())
                {
                    var act = action.GetString();
                    if (act is "create" or "delete") { count++; break; }
                }
            }
        }

        if (count > maxCount)
        {
            violations.Add(("plan", $"Resource count {count} exceeds limit of {maxCount}"));
        }
        return violations;
    }

    // -----------------------------------------------------------------------
    // ResourceTypeBlockedEvaluator
    // -----------------------------------------------------------------------
    private static List<(string, string)> EvaluateResourceTypeBlocked(string conditionParams, JsonDocument planJson)
    {
        var violations = new List<(string, string)>();
        var paramsDoc = JsonDocument.Parse(conditionParams);
        var blockedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bt in paramsDoc.RootElement.GetProperty("blockedTypes").EnumerateArray())
            blockedTypes.Add(bt.GetString()!);

        if (planJson.RootElement.TryGetProperty("resource_changes", out var resourceChanges))
        {
            foreach (var rc in resourceChanges.EnumerateArray())
            {
                var type = rc.GetProperty("type").GetString()!;
                if (!blockedTypes.Contains(type)) continue;

                // Skip pure deletes
                if (rc.TryGetProperty("change", out var change) &&
                    change.TryGetProperty("actions", out var actions))
                {
                    var actionList = new List<string>();
                    foreach (var a in actions.EnumerateArray()) actionList.Add(a.GetString()!);
                    if (actionList.Count == 1 && actionList[0] == "delete") continue;
                }

                var address = rc.GetProperty("address").GetString()!;
                violations.Add((address, $"Resource type '{type}' is blocked"));
            }
        }
        return violations;
    }

    // -----------------------------------------------------------------------
    // ResourceTypeRequiredTagsEvaluator
    // -----------------------------------------------------------------------
    private static List<(string, string)> EvaluateResourceTypeRequiredTags(string conditionParams, JsonDocument planJson)
    {
        var violations = new List<(string, string)>();
        var paramsDoc = JsonDocument.Parse(conditionParams);

        var resourceTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rt in paramsDoc.RootElement.GetProperty("resourceTypes").EnumerateArray())
            resourceTypes.Add(rt.GetString()!);

        var requiredTags = new List<string>();
        foreach (var tag in paramsDoc.RootElement.GetProperty("requiredTags").EnumerateArray())
            requiredTags.Add(tag.GetString()!);

        if (planJson.RootElement.TryGetProperty("resource_changes", out var resourceChanges))
        {
            foreach (var rc in resourceChanges.EnumerateArray())
            {
                var type = rc.GetProperty("type").GetString()!;
                if (!resourceTypes.Contains(type)) continue;

                // Skip pure deletes
                if (rc.TryGetProperty("change", out var change) &&
                    change.TryGetProperty("actions", out var actions))
                {
                    var actionList = new List<string>();
                    foreach (var a in actions.EnumerateArray()) actionList.Add(a.GetString()!);
                    if (actionList.Count == 1 && actionList[0] == "delete") continue;
                }

                var address = rc.GetProperty("address").GetString()!;
                var missingTags = new List<string>();

                if (rc.TryGetProperty("change", out var ch) &&
                    ch.TryGetProperty("after", out var after) &&
                    after.ValueKind == JsonValueKind.Object)
                {
                    if (after.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var tag in requiredTags)
                        {
                            if (!tags.TryGetProperty(tag, out _))
                                missingTags.Add(tag);
                        }
                    }
                    else
                    {
                        missingTags.AddRange(requiredTags);
                    }
                }
                else
                {
                    missingTags.AddRange(requiredTags);
                }

                if (missingTags.Count > 0)
                {
                    violations.Add((address, $"Missing required tags: [{string.Join(", ", missingTags)}]"));
                }
            }
        }
        return violations;
    }

    // -----------------------------------------------------------------------
    // CostLimitEvaluator
    // -----------------------------------------------------------------------
    private static List<(string, string)> EvaluateCostLimit(string conditionParams, AppCostEstimate? costEstimate)
    {
        var violations = new List<(string, string)>();
        if (costEstimate is null) return violations;

        var paramsDoc = JsonDocument.Parse(conditionParams);
        var maxMonthlyCost = paramsDoc.RootElement.GetProperty("maxMonthlyCost").GetDecimal();

        if (costEstimate.TotalMonthlyCost > maxMonthlyCost)
        {
            violations.Add(("cost_estimate",
                $"Estimated monthly cost ${costEstimate.TotalMonthlyCost:F2} exceeds limit of ${maxMonthlyCost:F2}"));
        }
        return violations;
    }

    // -----------------------------------------------------------------------
    // AttributeCheckEvaluator
    // -----------------------------------------------------------------------
    private static List<(string, string)> EvaluateAttributeCheck(string conditionParams, JsonDocument planJson)
    {
        var violations = new List<(string, string)>();
        var paramsDoc = JsonDocument.Parse(conditionParams);
        var resourceType = paramsDoc.RootElement.GetProperty("resourceType").GetString()!;
        var attribute = paramsDoc.RootElement.GetProperty("attribute").GetString()!;
        var expectedValue = paramsDoc.RootElement.GetProperty("expectedValue").GetString()!;

        if (planJson.RootElement.TryGetProperty("resource_changes", out var resourceChanges))
        {
            foreach (var rc in resourceChanges.EnumerateArray())
            {
                var type = rc.GetProperty("type").GetString()!;
                if (!string.Equals(type, resourceType, StringComparison.OrdinalIgnoreCase)) continue;

                // Skip pure deletes
                if (rc.TryGetProperty("change", out var change) &&
                    change.TryGetProperty("actions", out var actions))
                {
                    var actionList = new List<string>();
                    foreach (var a in actions.EnumerateArray()) actionList.Add(a.GetString()!);
                    if (actionList.Count == 1 && actionList[0] == "delete") continue;
                }

                var address = rc.GetProperty("address").GetString()!;

                if (rc.TryGetProperty("change", out var ch) &&
                    ch.TryGetProperty("after", out var after) &&
                    after.ValueKind == JsonValueKind.Object)
                {
                    if (after.TryGetProperty(attribute, out var attrValue))
                    {
                        var actualValue = attrValue.ValueKind == JsonValueKind.String
                            ? attrValue.GetString()
                            : attrValue.GetRawText();

                        if (!string.Equals(actualValue, expectedValue, StringComparison.OrdinalIgnoreCase))
                        {
                            violations.Add((address,
                                $"Attribute '{attribute}' value '{actualValue}' does not match expected '{expectedValue}'"));
                        }
                    }
                }
            }
        }
        return violations;
    }

    // -----------------------------------------------------------------------
    // RegionRestrictionEvaluator (new data-driven version)
    // -----------------------------------------------------------------------
    private static List<(string, string)> EvaluateRegionRestriction(string conditionParams, JsonDocument planJson)
    {
        var violations = new List<(string, string)>();
        var paramsDoc = JsonDocument.Parse(conditionParams);
        var allowedRegions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in paramsDoc.RootElement.GetProperty("allowedRegions").EnumerateArray())
            allowedRegions.Add(r.GetString()!);

        if (!planJson.RootElement.TryGetProperty("configuration", out var configuration)) return violations;
        if (!configuration.TryGetProperty("provider_config", out var providerConfig)) return violations;

        foreach (var provider in providerConfig.EnumerateObject())
        {
            if (TryExtractRegionFromProvider(provider.Value, out var region))
            {
                // Resolve variable references
                if (region.StartsWith("__var__"))
                {
                    var varName = region.Substring(7);
                    region = ResolveVariableValue(planJson, varName) ?? region;
                }

                if (!string.IsNullOrEmpty(region) && !region.StartsWith("__var__") && !allowedRegions.Contains(region))
                {
                    violations.Add(($"provider ({provider.Name})",
                        $"Provider region '{region}' is not in allowed regions: [{string.Join(", ", allowedRegions)}]"));
                }
            }
        }
        return violations;
    }

    private static string? ResolveVariableValue(JsonDocument planJson, string varName)
    {
        // Check planned_values or variables in the plan JSON
        if (planJson.RootElement.TryGetProperty("variables", out var variables) &&
            variables.TryGetProperty(varName, out var varObj) &&
            varObj.TryGetProperty("value", out var varValue) &&
            varValue.ValueKind == JsonValueKind.String)
        {
            return varValue.GetString();
        }

        // Also check configuration.root_module.variables for default values
        if (planJson.RootElement.TryGetProperty("configuration", out var config) &&
            config.TryGetProperty("root_module", out var rootModule) &&
            rootModule.TryGetProperty("variables", out var configVars) &&
            configVars.TryGetProperty(varName, out var configVar) &&
            configVar.TryGetProperty("default", out var defaultVal) &&
            defaultVal.ValueKind == JsonValueKind.String)
        {
            return defaultVal.GetString();
        }

        return null;
    }

    private static bool TryExtractRegionFromProvider(JsonElement providerElement, out string region)
    {
        region = string.Empty;

        if (providerElement.TryGetProperty("expressions", out var expressions) &&
            expressions.TryGetProperty("region", out var regionExpr))
        {
            // Check constant_value first
            if (regionExpr.TryGetProperty("constant_value", out var constantValue) &&
                constantValue.ValueKind == JsonValueKind.String)
            {
                region = constantValue.GetString()!;
                return true;
            }

            // Check for variable references — region might come from var.region
            if (regionExpr.TryGetProperty("references", out var refs) &&
                refs.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in refs.EnumerateArray())
                {
                    var refStr = r.GetString();
                    if (refStr != null && refStr.StartsWith("var."))
                    {
                        // Store the variable name — we'll resolve it later
                        region = $"__var__{refStr.Substring(4)}";
                        return true;
                    }
                }
            }
        }

        if (providerElement.TryGetProperty("region", out var directRegion) &&
            directRegion.ValueKind == JsonValueKind.String)
        {
            region = directRegion.GetString()!;
            return true;
        }

        return false;
    }

    // -----------------------------------------------------------------------
    // Legacy methods (backward compatibility)
    // -----------------------------------------------------------------------
    public Task<PolicyResult> EvaluateAsync(JsonDocument planJson, AppEnvironmentConfig envConfig, CancellationToken ct = default)
    {
        var plan = JsonSerializer.Deserialize<TerraformPlanJson>(planJson.RootElement.GetRawText(), SerializerOptions)
            ?? throw new InvalidOperationException("Failed to deserialize Terraform plan JSON.");

        var violations = new List<PolicyViolation>();
        int evaluatedRules = 0;

        evaluatedRules++;
        EvaluateNoPublicS3Buckets(plan, violations);
        evaluatedRules++;
        EvaluateEc2InstanceTypes(plan, envConfig, violations);
        evaluatedRules++;
        EvaluateMandatoryTags(plan, envConfig, violations);
        evaluatedRules++;
        EvaluateLegacyRegionRestriction(plan, envConfig, violations);

        var compliant = violations.Count == 0;
        return Task.FromResult(new PolicyResult(compliant, violations, evaluatedRules));
    }

    public Task LoadPoliciesAsync(string policyDir, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    private static void EvaluateNoPublicS3Buckets(TerraformPlanJson plan, List<PolicyViolation> violations)
    {
        foreach (var rc in plan.ResourceChanges)
        {
            if (rc.Type != "aws_s3_bucket" && rc.Type != "aws_s3_bucket_acl" && rc.Type != "aws_s3_bucket_website_configuration")
                continue;
            if (rc.Change.Actions.Contains("delete") && rc.Change.Actions.Count == 1) continue;
            var after = rc.Change.After;
            if (after == null || after.Value.ValueKind == JsonValueKind.Null) continue;

            if (after.Value.TryGetProperty("acl", out var aclElement) && aclElement.ValueKind == JsonValueKind.String)
            {
                var acl = aclElement.GetString();
                if (acl is "public-read" or "public-read-write" or "authenticated-read")
                {
                    violations.Add(new PolicyViolation("no-public-s3-buckets", rc.Address, $"S3 bucket has public ACL: {acl}", "High"));
                    continue;
                }
            }
            if (rc.Type == "aws_s3_bucket_website_configuration")
            {
                violations.Add(new PolicyViolation("no-public-s3-buckets", rc.Address, "S3 bucket has website configuration enabled, indicating public access", "High"));
                continue;
            }
            if (after.Value.TryGetProperty("website", out var websiteElement) && websiteElement.ValueKind == JsonValueKind.Object)
            {
                violations.Add(new PolicyViolation("no-public-s3-buckets", rc.Address, "S3 bucket has website configuration enabled, indicating public access", "High"));
            }
        }
    }

    private static void EvaluateEc2InstanceTypes(TerraformPlanJson plan, AppEnvironmentConfig envConfig, List<PolicyViolation> violations)
    {
        if (envConfig.AllowedInstanceTypes.Count == 0) return;
        var allowedTypes = new HashSet<string>(envConfig.AllowedInstanceTypes, StringComparer.OrdinalIgnoreCase);
        foreach (var rc in plan.ResourceChanges)
        {
            if (rc.Type != "aws_instance") continue;
            if (rc.Change.Actions.Contains("delete") && rc.Change.Actions.Count == 1) continue;
            var after = rc.Change.After;
            if (after == null || after.Value.ValueKind == JsonValueKind.Null) continue;
            if (after.Value.TryGetProperty("instance_type", out var instanceTypeElement) && instanceTypeElement.ValueKind == JsonValueKind.String)
            {
                var instanceType = instanceTypeElement.GetString()!;
                if (!allowedTypes.Contains(instanceType))
                    violations.Add(new PolicyViolation("ec2-instance-type-allowlist", rc.Address, $"EC2 instance type '{instanceType}' is not in the allowed list: [{string.Join(", ", envConfig.AllowedInstanceTypes)}]", "Medium"));
            }
        }
    }

    private static void EvaluateMandatoryTags(TerraformPlanJson plan, AppEnvironmentConfig envConfig, List<PolicyViolation> violations)
    {
        if (envConfig.MandatoryTags.Count == 0) return;
        foreach (var rc in plan.ResourceChanges)
        {
            if (rc.Change.Actions.Contains("delete") && rc.Change.Actions.Count == 1) continue;
            if (!rc.Change.Actions.Contains("create") && !rc.Change.Actions.Contains("update")) continue;
            var after = rc.Change.After;
            if (after == null || after.Value.ValueKind == JsonValueKind.Null) continue;
            if (!after.Value.TryGetProperty("tags", out var tagsElement))
            {
                if (IsTaggableResource(rc.Type))
                    violations.Add(new PolicyViolation("mandatory-tags", rc.Address, $"Resource is missing all mandatory tags: [{string.Join(", ", envConfig.MandatoryTags)}]", "Medium"));
                continue;
            }
            if (tagsElement.ValueKind == JsonValueKind.Null)
            {
                if (IsTaggableResource(rc.Type))
                    violations.Add(new PolicyViolation("mandatory-tags", rc.Address, $"Resource has null tags, missing mandatory tags: [{string.Join(", ", envConfig.MandatoryTags)}]", "Medium"));
                continue;
            }
            if (tagsElement.ValueKind == JsonValueKind.Object)
            {
                var missingTags = envConfig.MandatoryTags.Where(tag => !tagsElement.TryGetProperty(tag, out _)).ToList();
                if (missingTags.Count > 0)
                    violations.Add(new PolicyViolation("mandatory-tags", rc.Address, $"Resource is missing mandatory tags: [{string.Join(", ", missingTags)}]", "Medium"));
            }
        }
    }

    private static void EvaluateLegacyRegionRestriction(TerraformPlanJson plan, AppEnvironmentConfig envConfig, List<PolicyViolation> violations)
    {
        if (envConfig.AllowedRegions.Count == 0) return;
        var allowedRegions = new HashSet<string>(envConfig.AllowedRegions, StringComparer.OrdinalIgnoreCase);
        if (plan.Configuration?.ProviderConfig == null) return;
        foreach (var (key, providerConfig) in plan.Configuration.ProviderConfig)
        {
            if (!string.Equals(providerConfig.Name, "aws", StringComparison.OrdinalIgnoreCase)) continue;
            var configElement = JsonSerializer.SerializeToElement(plan.Configuration, SerializerOptions);
            if (configElement.TryGetProperty("provider_config", out var pcElement) &&
                pcElement.TryGetProperty(key, out var providerElement))
            {
                if (TryExtractRegionLegacy(providerElement, out var region) && !allowedRegions.Contains(region))
                    violations.Add(new PolicyViolation("region-restriction", $"provider.aws ({key})", $"Provider region '{region}' is not in the allowed regions: [{string.Join(", ", envConfig.AllowedRegions)}]", "High"));
            }
        }
    }

    private static bool TryExtractRegionLegacy(JsonElement providerElement, out string region)
    {
        region = string.Empty;
        if (providerElement.TryGetProperty("expressions", out var expressions) &&
            expressions.TryGetProperty("region", out var regionExpr) &&
            regionExpr.TryGetProperty("constant_value", out var constantValue) &&
            constantValue.ValueKind == JsonValueKind.String)
        {
            region = constantValue.GetString()!;
            return true;
        }
        if (providerElement.TryGetProperty("region", out var directRegion) && directRegion.ValueKind == JsonValueKind.String)
        {
            region = directRegion.GetString()!;
            return true;
        }
        return false;
    }

    private static bool IsTaggableResource(string resourceType)
    {
        return resourceType.StartsWith("aws_", StringComparison.OrdinalIgnoreCase);
    }
}

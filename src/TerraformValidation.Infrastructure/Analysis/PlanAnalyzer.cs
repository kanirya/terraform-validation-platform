using System.Text.Json;
using System.Text.Json.Serialization;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Analysis;

public class PlanAnalyzer : IPlanAnalyzer
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly HashSet<string> HighRiskIamTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "aws_iam_role", "aws_iam_policy", "aws_iam_user",
        "aws_iam_group", "aws_iam_role_policy", "aws_iam_role_policy_attachment",
        "aws_iam_user_policy", "aws_iam_user_policy_attachment",
        "aws_iam_group_policy", "aws_iam_group_policy_attachment",
        "aws_iam_instance_profile", "aws_iam_access_key",
        "aws_iam_service_linked_role", "aws_iam_openid_connect_provider"
    };

    private static readonly HashSet<string> MediumRiskNetworkTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "aws_security_group", "aws_security_group_rule",
        "aws_vpc", "aws_subnet",
        "aws_network_acl", "aws_network_interface",
        "aws_network_acl_rule", "aws_network_acl_association"
    };

    public PlanAnalysis Analyze(JsonDocument planJson)
    {
        var plan = JsonSerializer.Deserialize<TerraformPlanJson>(planJson.RootElement.GetRawText(), SerializerOptions)
            ?? throw new InvalidOperationException("Failed to deserialize Terraform plan JSON.");

        var resourceChanges = new List<ResourceChange>();
        int creates = 0, updates = 0, destroys = 0;

        foreach (var rc in plan.ResourceChanges)
        {
            var actions = rc.Change.Actions;

            // Skip no-op and read actions
            if (actions.Count == 1 && (actions[0] == "no-op" || actions[0] == "read"))
                continue;

            var changeType = CategorizeChange(actions);
            var isReplace = actions.Contains("delete") && actions.Contains("create");
            var riskLevel = ClassifyRisk(rc.Type, changeType);
            var riskReasons = BuildRiskReasons(rc.Type, changeType, riskLevel);
            if (isReplace)
                riskReasons.Insert(0, "Resource will be replaced (destroyed and re-created)");

            var before = ConvertJsonElementToDict(rc.Change.Before);
            var after = ConvertJsonElementToDict(rc.Change.After);

            // Count like Terraform's summary: a replace is one add and one destroy.
            if (isReplace) { creates++; destroys++; }
            else switch (changeType)
            {
                case "create": creates++; break;
                case "update": updates++; break;
                case "destroy": destroys++; break;
            }

            resourceChanges.Add(new ResourceChange(
                rc.Address,
                rc.Type,
                changeType,
                riskLevel,
                before,
                after,
                riskReasons));
        }

        var driftIndicators = DetectDrift(plan);
        var overallRisk = resourceChanges.Count > 0
            ? resourceChanges.Max(r => r.RiskLevel)
            : RiskLevel.Low;

        var summary = new PlanSummary(
            TotalChanges: resourceChanges.Count, // resources changed (a replace counts once)
            Creates: creates,
            Updates: updates,
            Destroys: destroys);

        return new PlanAnalysis(summary, resourceChanges, driftIndicators, overallRisk);
    }

    public string SerializeAnalysis(PlanAnalysis analysis)
        => JsonSerializer.Serialize(analysis, SerializerOptions);

    public PlanAnalysis ParseAnalysis(string json)
        => JsonSerializer.Deserialize<PlanAnalysis>(json, SerializerOptions)
           ?? throw new InvalidOperationException("Failed to parse PlanAnalysis JSON.");

    private static string CategorizeChange(List<string> actions)
    {
        if (actions.Contains("delete") && actions.Contains("create"))
            return "destroy"; // replace → treated as destroy (high risk)

        if (actions.Contains("delete"))
            return "destroy";

        if (actions.Contains("create"))
            return "create";

        if (actions.Contains("update"))
            return "update";

        return "update"; // fallback
    }

    private static RiskLevel ClassifyRisk(string resourceType, string changeType)
    {
        if (changeType == "destroy")
            return RiskLevel.High;

        if (HighRiskIamTypes.Contains(resourceType) || resourceType.StartsWith("aws_iam_", StringComparison.OrdinalIgnoreCase))
            return RiskLevel.High;

        if (MediumRiskNetworkTypes.Contains(resourceType) || resourceType.StartsWith("aws_network_", StringComparison.OrdinalIgnoreCase))
            return RiskLevel.Medium;

        return RiskLevel.Low;
    }

    private static List<string> BuildRiskReasons(string resourceType, string changeType, RiskLevel riskLevel)
    {
        var reasons = new List<string>();

        if (changeType == "destroy")
            reasons.Add("Resource destruction is a high-risk operation");

        if (HighRiskIamTypes.Contains(resourceType) || resourceType.StartsWith("aws_iam_", StringComparison.OrdinalIgnoreCase))
            reasons.Add($"IAM resource modification: {resourceType}");

        if (MediumRiskNetworkTypes.Contains(resourceType) || resourceType.StartsWith("aws_network_", StringComparison.OrdinalIgnoreCase))
            reasons.Add($"Network/security resource modification: {resourceType}");

        if (reasons.Count == 0)
            reasons.Add($"Standard {changeType} operation");

        return reasons;
    }

    private static List<DriftIndicator> DetectDrift(TerraformPlanJson plan)
    {
        var indicators = new List<DriftIndicator>();

        if (plan.PriorState?.Values?.RootModule?.Resources == null)
            return indicators;

        // Build a set of addresses that have update actions in resource_changes
        var updatedAddresses = new HashSet<string>(
            plan.ResourceChanges
                .Where(rc => rc.Change.Actions.Contains("update"))
                .Select(rc => rc.Address));

        // Build a lookup of planned values by address
        var plannedResources = new Dictionary<string, TerraformResource>();
        if (plan.PlannedValues?.RootModule?.Resources != null)
        {
            foreach (var r in plan.PlannedValues.RootModule.Resources)
                plannedResources[r.Address] = r;
        }

        foreach (var priorResource in plan.PriorState.Values.RootModule.Resources)
        {
            // Only flag drift for resources that are NOT being explicitly updated
            if (updatedAddresses.Contains(priorResource.Address))
                continue;

            if (!plannedResources.TryGetValue(priorResource.Address, out var plannedResource))
                continue;

            var driftedAttrs = FindDriftedAttributes(priorResource.Values, plannedResource.Values);
            if (driftedAttrs.Count > 0)
            {
                indicators.Add(new DriftIndicator(
                    priorResource.Address,
                    $"Drift detected: {driftedAttrs.Count} attribute(s) differ between prior state and planned values",
                    driftedAttrs));
            }
        }

        return indicators;
    }

    private static List<string> FindDriftedAttributes(JsonElement? prior, JsonElement? planned)
    {
        var drifted = new List<string>();

        if (prior == null || planned == null)
            return drifted;

        if (prior.Value.ValueKind != JsonValueKind.Object || planned.Value.ValueKind != JsonValueKind.Object)
            return drifted;

        foreach (var prop in prior.Value.EnumerateObject())
        {
            if (!planned.Value.TryGetProperty(prop.Name, out var plannedValue))
            {
                drifted.Add(prop.Name);
                continue;
            }

            if (prop.Value.GetRawText() != plannedValue.GetRawText())
                drifted.Add(prop.Name);
        }

        return drifted;
    }

    private static Dictionary<string, object>? ConvertJsonElementToDict(JsonElement? element)
    {
        if (element == null || element.Value.ValueKind == JsonValueKind.Null)
            return null;

        if (element.Value.ValueKind != JsonValueKind.Object)
            return null;

        var dict = new Dictionary<string, object>();
        foreach (var prop in element.Value.EnumerateObject())
        {
            dict[prop.Name] = ConvertJsonElement(prop.Value);
        }
        return dict;
    }

    private static object ConvertJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString()!,
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null!,
        JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonElement).ToList(),
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => p.Name, p => ConvertJsonElement(p.Value)),
        _ => element.GetRawText()
    };
}

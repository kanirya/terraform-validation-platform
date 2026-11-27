using System.Text.Json;
using System.Text.Json.Nodes;

namespace TerraformValidation.Infrastructure.Analysis;

/// <summary>
/// Replaces sensitive values in <c>terraform show -json</c> output before the plan is stored, shown or
/// sent anywhere (Requirements 11.3, 22.2). Terraform writes sensitive values in clear text and marks
/// them with parallel structures (<c>after_sensitive</c>, <c>before_sensitive</c>, <c>sensitive_values</c>,
/// output <c>sensitive</c> flags, and <c>sensitive</c> on declared variables); this class applies those
/// marks.
/// </summary>
public static class PlanSensitiveValueMasker
{
    public const string Placeholder = "(sensitive value)";

    /// <summary>Returns the masked plan JSON, or null when the input is not a JSON object.</summary>
    public static string? Mask(string? planJson)
    {
        if (string.IsNullOrWhiteSpace(planJson)) return planJson;
        JsonNode? root;
        try { root = JsonNode.Parse(planJson); }
        catch (JsonException) { return null; }
        if (root is not JsonObject plan) return null;

        MaskChanges(plan["resource_changes"] as JsonArray);
        MaskChanges(plan["resource_drift"] as JsonArray);
        MaskOutputChanges(plan["output_changes"] as JsonObject);
        MaskValuesTree(plan["planned_values"] as JsonObject);
        if (plan["prior_state"] is JsonObject prior)
            MaskValuesTree(prior["values"] as JsonObject);
        MaskVariables(plan);

        return plan.ToJsonString();
    }

    private static void MaskChanges(JsonArray? changes)
    {
        if (changes is null) return;
        foreach (var item in changes)
        {
            if (item?["change"] is not JsonObject change) continue;
            MaskMember(change, "before", change["before_sensitive"]);
            MaskMember(change, "after", change["after_sensitive"]);
        }
    }

    private static void MaskOutputChanges(JsonObject? outputs)
    {
        if (outputs is null) return;
        foreach (var (_, node) in outputs)
        {
            if (node is not JsonObject change) continue;
            MaskMember(change, "before", change["before_sensitive"]);
            MaskMember(change, "after", change["after_sensitive"]);
        }
    }

    /// <summary>Masks a <c>values</c> representation: outputs plus a module tree of resources.</summary>
    private static void MaskValuesTree(JsonObject? values)
    {
        if (values is null) return;
        if (values["outputs"] is JsonObject outputs)
        {
            foreach (var (_, node) in outputs)
            {
                if (node is JsonObject output && output["sensitive"] is JsonValue s && s.TryGetValue<bool>(out var isSensitive) && isSensitive)
                    output["value"] = Placeholder;
            }
        }
        MaskModule(values["root_module"] as JsonObject);
    }

    private static void MaskModule(JsonObject? module)
    {
        if (module is null) return;
        if (module["resources"] is JsonArray resources)
        {
            foreach (var item in resources)
            {
                if (item is not JsonObject resource) continue;
                MaskMember(resource, "values", resource["sensitive_values"]);
            }
        }
        if (module["child_modules"] is JsonArray children)
            foreach (var child in children)
                MaskModule(child as JsonObject);
    }

    private static void MaskVariables(JsonObject plan)
    {
        if (plan["variables"] is not JsonObject variables) return;
        var declared = plan["configuration"]?["root_module"]?["variables"] as JsonObject;
        foreach (var (name, node) in variables.ToList())
        {
            var sensitive = declared?[name]?["sensitive"] is JsonValue s && s.TryGetValue<bool>(out var b) && b;
            if (sensitive && node is JsonObject variable)
                variable["value"] = Placeholder;
        }
    }

    /// <summary>
    /// Returns <paramref name="value"/> with every position marked true in <paramref name="mask"/>
    /// replaced by the placeholder. The mask mirrors the value: <c>true</c> marks the whole value,
    /// objects and arrays mark members and elements.
    /// </summary>
    internal static JsonNode? Apply(JsonNode? value, JsonNode? mask)
    {
        switch (mask)
        {
            case null:
                return value;
            case JsonValue flag when flag.TryGetValue<bool>(out var whole):
                return whole && value is not null ? JsonValue.Create(Placeholder) : value;
            case JsonObject maskObject when value is JsonObject valueObject:
                foreach (var (key, childMask) in maskObject)
                {
                    if (valueObject.ContainsKey(key))
                        valueObject[key] = Apply(Detach(valueObject, key), childMask);
                }
                return valueObject;
            case JsonArray maskArray when value is JsonArray valueArray:
                for (var i = 0; i < valueArray.Count && i < maskArray.Count; i++)
                {
                    var element = valueArray[i];
                    valueArray[i] = null; // detach before re-adding
                    valueArray[i] = Apply(element, maskArray[i]);
                }
                return valueArray;
            default:
                return value;
        }
    }

    private static void MaskMember(JsonObject parent, string key, JsonNode? mask)
    {
        if (mask is null || !parent.ContainsKey(key)) return;
        parent[key] = Apply(Detach(parent, key), mask);
    }

    private static JsonNode? Detach(JsonObject parent, string key)
    {
        var node = parent[key];
        parent[key] = null;
        return node;
    }
}

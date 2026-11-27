using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Prepares Terraform state, variable files and configuration for an external AI provider:
/// sensitive values are removed and the size is bounded. Terraform state stores every attribute in
/// clear text (database passwords, private keys, access keys), so it must never be sent as-is.
/// </summary>
public static partial class AiContextRedactor
{
    public const string Redacted = "[REDACTED]";
    public const int DefaultMaxChars = 120_000;

    /// <summary>
    /// Returns a redacted copy of a Terraform state file: attributes listed in each instance's
    /// <c>sensitive_attributes</c>, attributes whose names look secret, sensitive outputs and
    /// provider-private data are replaced. Invalid JSON yields null (nothing is sent).
    /// </summary>
    public static string? RedactState(string? stateJson, int maxChars = DefaultMaxChars)
    {
        if (string.IsNullOrWhiteSpace(stateJson)) return null;
        JsonNode? root;
        try { root = JsonNode.Parse(stateJson); }
        catch (JsonException) { return null; }
        if (root is not JsonObject state) return null;

        if (state["outputs"] is JsonObject outputs)
        {
            foreach (var (name, node) in outputs)
            {
                if (node is not JsonObject output) continue;
                var sensitive = output["sensitive"] is JsonValue s && s.TryGetValue<bool>(out var b) && b;
                if (sensitive || SecretScrubber.IsSensitiveName(name))
                    output["value"] = Redacted;
            }
        }

        if (state["resources"] is JsonArray resources)
        {
            foreach (var resource in resources)
            {
                if (resource?["instances"] is not JsonArray instances) continue;
                foreach (var instanceNode in instances)
                {
                    if (instanceNode is not JsonObject instance) continue;
                    instance.Remove("private"); // base64 provider data, may embed secrets
                    if (instance["attributes"] is JsonObject attributes)
                    {
                        RedactSensitivePaths(attributes, instance["sensitive_attributes"] as JsonArray);
                        RedactByName(attributes);
                    }
                }
            }
        }

        return Truncate(Scrub(state.ToJsonString()), maxChars, "state");
    }

    /// <summary>Masks values of variables with secret-looking names in .tfvars (HCL) or .tfvars.json content.</summary>
    public static string RedactTfvars(string content, string fileName)
    {
        if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (JsonNode.Parse(content) is JsonObject obj)
                {
                    RedactByName(obj);
                    return Scrub(obj.ToJsonString());
                }
            }
            catch (JsonException) { }
        }
        var masked = TfvarsAssignment().Replace(content, m =>
            SecretScrubber.IsSensitiveName(m.Groups["key"].Value) ? $"{m.Groups["lead"].Value}= \"{Redacted}\"" : m.Value);
        return Scrub(masked);
    }

    /// <summary>Removes AWS key material and other credential patterns from configuration text.</summary>
    public static string RedactConfig(string configText, int maxChars = DefaultMaxChars)
    {
        var masked = SensitiveHclAssignment().Replace(configText, m =>
            SecretScrubber.IsSensitiveName(m.Groups["key"].Value) ? $"{m.Groups["lead"].Value}= \"{Redacted}\"" : m.Value);
        return Truncate(Scrub(masked), maxChars, "configuration");
    }

    /// <summary>Pattern-based redaction: AWS keys, provider API keys, JWTs, PEM keys, URL credentials, key=value secrets.</summary>
    public static string Scrub(string text) =>
        SecretScrubber.ScrubText(SanitizeHelper.Sanitize(text)) ?? Redacted;

    public static string Truncate(string text, int maxChars, string what) =>
        text.Length <= maxChars ? text : text[..maxChars] + $"\n... [{what} truncated: {text.Length - maxChars} more characters not sent]";

    private static void RedactSensitivePaths(JsonObject attributes, JsonArray? sensitivePaths)
    {
        if (sensitivePaths is null) return;
        foreach (var pathNode in sensitivePaths)
        {
            if (pathNode is not JsonArray steps || steps.Count == 0) continue;
            JsonNode? current = attributes;
            JsonNode? parent = null;
            object? lastKey = null;
            foreach (var step in steps)
            {
                parent = current;
                var value = step?["value"];
                if (value is null) { current = null; break; }
                if (current is JsonObject o && value.GetValueKind() == JsonValueKind.String)
                {
                    lastKey = value.GetValue<string>();
                    current = o[(string)lastKey];
                }
                else if (current is JsonArray a && value.GetValueKind() == JsonValueKind.Number)
                {
                    var index = value.GetValue<int>();
                    lastKey = index;
                    current = index >= 0 && index < a.Count ? a[index] : null;
                }
                else { current = null; break; }
            }
            if (current is null && lastKey is null) continue;
            switch (parent)
            {
                case JsonObject po when lastKey is string key && po.ContainsKey(key):
                    po[key] = Redacted;
                    break;
                case JsonArray pa when lastKey is int i && i >= 0 && i < pa.Count:
                    pa[i] = Redacted;
                    break;
            }
        }
    }

    /// <summary>Recursively replaces values whose key names look like secrets.</summary>
    private static void RedactByName(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(kv => kv.Key).ToList())
                {
                    var child = obj[key];
                    if (SecretScrubber.IsSensitiveName(key) && child is JsonValue)
                        obj[key] = Redacted;
                    else
                        RedactByName(child);
                }
                break;
            case JsonArray arr:
                foreach (var item in arr) RedactByName(item);
                break;
        }
    }

    [GeneratedRegex(@"(?m)^(?<lead>[ \t]*(?<key>[A-Za-z_][A-Za-z0-9_-]*)[ \t]*)=[ \t]*(?:""[^""\n]*""|[^\n#]*)")]
    private static partial Regex TfvarsAssignment();

    [GeneratedRegex(@"(?m)^(?<lead>[ \t]*(?<key>[A-Za-z_][A-Za-z0-9_-]*)[ \t]*)=[ \t]*""[^""\n]*""")]
    private static partial Regex SensitiveHclAssignment();
}

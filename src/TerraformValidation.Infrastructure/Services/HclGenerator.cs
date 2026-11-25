using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Services;

public class HclGenerator : IHclGenerator
{
    private readonly IResourceSchemaProvider _schemaProvider;
    private readonly ITerraformFormatter _formatter;
    private readonly ILogger<HclGenerator> _logger;

    // Edges whose EdgeType is this (case-insensitive) express an ordering dependency with no
    // attribute reference and are emitted as `depends_on` rather than an interpolation.
    private const string DependencyEdgeType = "dependency";

    private static readonly Dictionary<(string SourceType, string TargetType), ReferenceMapping> _referenceMappings = new()
    {
        [("aws_instance", "aws_subnet")] = new("subnet_id", "aws_subnet", "id", ReferenceStyle.Direct),
        [("aws_instance", "aws_security_group")] = new("vpc_security_group_ids", "aws_security_group", "id", ReferenceStyle.List),
        [("aws_instance", "aws_iam_role")] = new("iam_instance_profile", "aws_iam_instance_profile", "name", ReferenceStyle.Direct),
        [("aws_subnet", "aws_vpc")] = new("vpc_id", "aws_vpc", "id", ReferenceStyle.Direct),
        [("aws_security_group", "aws_vpc")] = new("vpc_id", "aws_vpc", "id", ReferenceStyle.Direct),
        [("aws_internet_gateway", "aws_vpc")] = new("vpc_id", "aws_vpc", "id", ReferenceStyle.Direct),
        [("aws_nat_gateway", "aws_subnet")] = new("subnet_id", "aws_subnet", "id", ReferenceStyle.Direct),
        [("aws_db_instance", "aws_subnet")] = new("db_subnet_group_name", "aws_db_subnet_group", "name", ReferenceStyle.SubnetGroup),
        [("aws_db_instance", "aws_security_group")] = new("vpc_security_group_ids", "aws_security_group", "id", ReferenceStyle.List),
        [("aws_lambda_function", "aws_iam_role")] = new("role", "aws_iam_role", "arn", ReferenceStyle.Direct),
        [("aws_lambda_function", "aws_sqs_queue")] = new("event_source_arn", "aws_sqs_queue", "arn", ReferenceStyle.EventSourceMapping),
        [("aws_ecs_service", "aws_ecs_cluster")] = new("cluster", "aws_ecs_cluster", "arn", ReferenceStyle.Direct),
        [("aws_lb", "aws_subnet")] = new("subnets", "aws_subnet", "id", ReferenceStyle.List),
        [("aws_lb", "aws_security_group")] = new("security_groups", "aws_security_group", "id", ReferenceStyle.List),
        [("aws_route_table", "aws_vpc")] = new("vpc_id", "aws_vpc", "id", ReferenceStyle.Direct),
        [("aws_route_table", "aws_internet_gateway")] = new("gateway_id", "aws_internet_gateway", "id", ReferenceStyle.Route),
        [("aws_route_table", "aws_nat_gateway")] = new("nat_gateway_id", "aws_nat_gateway", "id", ReferenceStyle.Route),
    };

    private static readonly Dictionary<string, (string OutputSuffix, string Attribute)> _outputMappings = new()
    {
        ["aws_instance"] = ("public_ip", "public_ip"),
        ["aws_s3_bucket"] = ("arn", "arn"),
        ["aws_db_instance"] = ("endpoint", "endpoint"),
        ["aws_lb"] = ("dns_name", "dns_name"),
        ["aws_lambda_function"] = ("arn", "arn"),
        ["aws_vpc"] = ("id", "id"),
        ["aws_iam_role"] = ("arn", "arn"),
        ["aws_sqs_queue"] = ("url", "url"),
        ["aws_sns_topic"] = ("arn", "arn"),
    };

    public HclGenerator(
        IResourceSchemaProvider schemaProvider,
        ITerraformFormatter formatter,
        ILogger<HclGenerator> logger)
    {
        _schemaProvider = schemaProvider;
        _formatter = formatter;
        _logger = logger;
    }

    public GeneratedTerraformResult Generate(List<DesignNode> nodes, List<DesignEdge> edges)
        => Generate(nodes, edges, HclGenerationOptions.Default);

    public GeneratedTerraformResult Generate(List<DesignNode> nodes, List<DesignEdge> edges, HclGenerationOptions options)
    {
        options ??= HclGenerationOptions.Default;

        var files = new Dictionary<string, string>();
        var warnings = new List<string>();

        if (nodes.Count == 0)
        {
            warnings.Add("No resources found in design. Generated files will be minimal.");
        }

        if (options.AsModule && options.Backend != null)
        {
            warnings.Add("Backend configuration is ignored in module packaging mode; a backend belongs to the root module that consumes this module.");
        }

        // Determine region from node configs or default
        var region = ExtractRegionFromNodes(nodes) ?? "us-east-1";

        // Resource blocks (main.tf body)
        var mainTf = new StringBuilder();
        foreach (var node in nodes)
        {
            var relatedEdges = edges
                .Where(e => e.SourceNodeId == node.Id || e.TargetNodeId == node.Id)
                .ToList();

            var resourceBlock = GenerateResourceBlock(node, relatedEdges, nodes);
            mainTf.AppendLine(resourceBlock);
            mainTf.AppendLine();

            // Partial generation: valid nodes still emit; warn per node on unresolved required properties.
            warnings.AddRange(ValidateNodeConfig(node));
        }

        // Generate additional resources from special edge mappings
        var additionalBlocks = GenerateAdditionalResources(nodes, edges);
        if (!string.IsNullOrWhiteSpace(additionalBlocks))
        {
            mainTf.AppendLine(additionalBlocks);
        }

        var mainContent = Normalize(mainTf.ToString());
        var variablesContent = Normalize(GenerateVariablesFile(nodes));
        var outputsContent = Normalize(GenerateOutputsFile(nodes));
        var providersContent = Normalize(GenerateProvidersFile(region, options));
        var settingsContent = GenerateTerraformSettingsFile(options);

        if (options.SeparateFiles)
        {
            files["main.tf"] = mainContent;
            files["variables.tf"] = variablesContent;
            files["outputs.tf"] = outputsContent;
            files["providers.tf"] = providersContent;
            if (!string.IsNullOrWhiteSpace(settingsContent))
            {
                files["terraform.tf"] = Normalize(settingsContent);
            }
        }
        else
        {
            // Consolidated single-file output; ordering mirrors idiomatic layout.
            var combined = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(settingsContent))
            {
                combined.AppendLine(settingsContent.TrimEnd());
                combined.AppendLine();
            }
            combined.AppendLine(providersContent.TrimEnd());
            combined.AppendLine();
            combined.AppendLine(variablesContent.TrimEnd());
            combined.AppendLine();
            combined.AppendLine(mainContent.TrimEnd());
            combined.AppendLine();
            combined.AppendLine(outputsContent.TrimEnd());
            files["main.tf"] = Normalize(combined.ToString());
        }

        _logger.LogInformation(
            "Generated Terraform files: {FileCount} files, {ResourceCount} resources, {WarningCount} warnings (module={Module}, separateFiles={Separate})",
            files.Count, nodes.Count, warnings.Count, options.AsModule, options.SeparateFiles);

        return new GeneratedTerraformResult(files, warnings);
    }

    public string GenerateForNode(DesignNode node, List<DesignEdge> edges, List<DesignNode> allNodes)
    {
        ArgumentNullException.ThrowIfNull(node);
        edges ??= new List<DesignEdge>();
        allNodes ??= new List<DesignNode> { node };

        // Mirror full-generation edge selection so the per-resource view is byte-for-byte
        // identical to this node's block within the complete main.tf output (AC 7.8, Property 20).
        var relatedEdges = edges
            .Where(e => e.SourceNodeId == node.Id || e.TargetNodeId == node.Id)
            .ToList();

        var resourceBlock = GenerateResourceBlock(node, relatedEdges, allNodes);

        // Apply the same canonical formatter used for main.tf so indentation/alignment match.
        return Normalize(resourceBlock).TrimEnd();
    }

    public string GenerateResourceBlock(DesignNode node, List<DesignEdge> relatedEdges, List<DesignNode> allNodes)
    {
        var sb = new StringBuilder();
        var schema = _schemaProvider.GetSchema(node.ResourceType);
        var config = DeserializeConfig(node.ConfigJson);
        var indent = "  ";

        var resourceType = SanitizeName(node.ResourceType);
        var name = SanitizeName(node.TerraformName);

        sb.AppendLine($"resource \"{EscapeHclString(resourceType)}\" \"{EscapeHclString(name)}\" {{");

        // Track which attributes have been set to avoid duplicates
        var setAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Write properties from config
        foreach (var (key, value) in config)
        {
            if (IsEmptyValue(value))
                continue;

            // Injection safety: never emit an attribute whose key is not a valid identifier.
            if (!IsValidIdentifier(key))
            {
                _logger.LogWarning(
                    "Skipping property with invalid identifier '{Key}' on {Node}",
                    key, node.Label);
                continue;
            }

            var propSchema = schema?.Properties.FirstOrDefault(p => p.Name == key);

            // Sensitive properties are always routed to a sensitive variable, never a literal.
            if (propSchema?.Sensitive == true)
            {
                sb.AppendLine($"{indent}{key} = var.{name}_{key}");
                setAttributes.Add(key);
                continue;
            }

            // If property is marked as variable, use variable reference
            if (propSchema?.IsVariable == true)
            {
                sb.AppendLine($"{indent}{key} = var.{name}_{key}");
                setAttributes.Add(key);
                continue;
            }

            var hclValue = FormatHclValue(key, value, indent);
            if (hclValue != null)
            {
                sb.AppendLine($"{indent}{key} = {hclValue}");
                setAttributes.Add(key);
            }
        }

        // Ensure every schema-sensitive property is emitted as a variable reference even when the
        // (never-persisted) secret is absent from config, so required secrets are still wired up.
        if (schema != null)
        {
            foreach (var prop in schema.Properties.Where(p => p.Sensitive))
            {
                if (setAttributes.Contains(prop.Name))
                    continue;

                sb.AppendLine($"{indent}{prop.Name} = var.{name}_{prop.Name}");
                setAttributes.Add(prop.Name);
            }
        }

        // Resolve edges where this node is the source (reference edges only -> interpolations).
        var outgoingReferenceEdges = relatedEdges
            .Where(e => e.SourceNodeId == node.Id && !IsDependencyEdge(e))
            .ToList();
        var edgeRefs = ResolveEdgeReferences(node, outgoingReferenceEdges, allNodes, setAttributes);
        foreach (var line in edgeRefs)
        {
            sb.AppendLine($"{indent}{line}");
        }

        // Resolve parent containment references
        if (!string.IsNullOrEmpty(node.ParentNodeId))
        {
            var parentNode = allNodes.FirstOrDefault(n => n.Id.ToString() == node.ParentNodeId);
            if (parentNode != null)
            {
                var parentRefs = ResolveParentReference(node, parentNode, setAttributes);
                foreach (var line in parentRefs)
                {
                    sb.AppendLine($"{indent}{line}");
                }
            }
        }

        // Dependency-typed edges become an explicit depends_on entry (AC 7.4).
        var dependsOnRefs = relatedEdges
            .Where(e => e.SourceNodeId == node.Id && IsDependencyEdge(e))
            .Select(e => allNodes.FirstOrDefault(n => n.Id == e.TargetNodeId))
            .Where(n => n != null)
            .Select(n => $"{SanitizeName(n!.ResourceType)}.{SanitizeName(n.TerraformName)}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (dependsOnRefs.Count > 0)
        {
            sb.AppendLine($"{indent}depends_on = [{string.Join(", ", dependsOnRefs)}]");
        }

        sb.AppendLine("}");
        return sb.ToString().TrimEnd();
    }

    public string GenerateVariablesFile(List<DesignNode> nodes)
    {
        var sb = new StringBuilder();

        // Always generate region variable
        sb.AppendLine("variable \"region\" {");
        sb.AppendLine("  type        = string");
        sb.AppendLine("  default     = \"us-east-1\"");
        sb.AppendLine("  description = \"AWS region for resource deployment\"");
        sb.AppendLine("}");

        foreach (var node in nodes)
        {
            var schema = _schemaProvider.GetSchema(node.ResourceType);
            if (schema == null) continue;

            var config = DeserializeConfig(node.ConfigJson);
            var name = SanitizeName(node.TerraformName);

            // Sensitive variables: declared for every schema-sensitive property, with sensitive = true
            // and NO default (the literal secret is never emitted). (AC 7.5, 27.2)
            foreach (var prop in schema.Properties.Where(p => p.Sensitive))
            {
                var varName = $"{name}_{prop.Name}";
                var tfType = MapPropertyTypeToTerraformType(prop.Type);
                var description = prop.Description ?? $"{prop.DisplayName} for {node.Label} (sensitive)";

                sb.AppendLine();
                sb.AppendLine($"variable \"{EscapeHclString(varName)}\" {{");
                sb.AppendLine($"  type        = {tfType}");
                sb.AppendLine("  sensitive   = true");
                sb.AppendLine($"  description = \"{EscapeHclString(description)}\"");
                sb.AppendLine("}");
            }

            // Non-sensitive extracted variables (IsVariable) keep their default from config.
            var variableProps = schema.Properties.Where(p => p.IsVariable && !p.Sensitive).ToList();
            foreach (var prop in variableProps)
            {
                if (!config.TryGetValue(prop.Name, out var value) || IsEmptyValue(value))
                    continue;

                var varName = $"{name}_{prop.Name}";
                var tfType = MapPropertyTypeToTerraformType(prop.Type);
                var defaultValue = FormatVariableDefault(value, prop.Type);

                sb.AppendLine();
                sb.AppendLine($"variable \"{EscapeHclString(varName)}\" {{");
                sb.AppendLine($"  type        = {tfType}");

                if (defaultValue != null)
                {
                    sb.AppendLine($"  default     = {defaultValue}");
                }

                var description = prop.Description ?? $"{prop.DisplayName} for {node.Label}";
                sb.AppendLine($"  description = \"{EscapeHclString(description)}\"");
                sb.AppendLine("}");
            }
        }

        return sb.ToString();
    }

    public string GenerateOutputsFile(List<DesignNode> nodes)
    {
        var sb = new StringBuilder();
        var first = true;

        foreach (var node in nodes)
        {
            if (!_outputMappings.TryGetValue(node.ResourceType, out var mapping))
                continue;

            if (!first)
                sb.AppendLine();
            first = false;

            var name = SanitizeName(node.TerraformName);
            var resourceType = SanitizeName(node.ResourceType);
            var outputName = $"{name}_{mapping.OutputSuffix}";
            sb.AppendLine($"output \"{EscapeHclString(outputName)}\" {{");
            sb.AppendLine($"  value       = {resourceType}.{name}.{mapping.Attribute}");
            sb.AppendLine($"  description = \"{EscapeHclString($"{node.Label} {mapping.OutputSuffix}")}\"");
            sb.AppendLine("}");
        }

        if (first)
        {
            // No outputs generated, add comment
            sb.AppendLine("# No outputs generated - add resources with exportable attributes");
        }

        return sb.ToString();
    }

    public string GenerateProviderBlock(string region)
    {
        // Backward-compatible: emits required_providers + the provider configuration (providers.tf).
        var sb = new StringBuilder();
        sb.AppendLine("terraform {");
        sb.AppendLine("  required_providers {");
        sb.AppendLine("    aws = {");
        sb.AppendLine("      source  = \"hashicorp/aws\"");
        sb.AppendLine("      version = \"~> 5.0\"");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("provider \"aws\" {");
        sb.AppendLine("  region = var.region");
        sb.AppendLine("}");
        return sb.ToString().TrimEnd();
    }

    // --- File composition helpers ---

    private string GenerateProvidersFile(string region, HclGenerationOptions options)
    {
        if (options.AsModule)
        {
            // A module declares its provider requirements but inherits provider configuration
            // from the calling root module, so no `provider` block is emitted.
            var moduleSb = new StringBuilder();
            moduleSb.AppendLine("terraform {");
            moduleSb.AppendLine("  required_providers {");
            moduleSb.AppendLine("    aws = {");
            moduleSb.AppendLine("      source  = \"hashicorp/aws\"");
            moduleSb.AppendLine("      version = \"~> 5.0\"");
            moduleSb.AppendLine("    }");
            moduleSb.AppendLine("  }");
            moduleSb.AppendLine("}");
            return moduleSb.ToString().TrimEnd();
        }

        return GenerateProviderBlock(region);
    }

    private static string GenerateTerraformSettingsFile(HclGenerationOptions options)
    {
        // Modules do not declare a root-level backend; the caller owns state configuration.
        if (options.AsModule)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine("terraform {");
        sb.AppendLine("  required_version = \">= 1.0\"");

        if (options.Backend != null)
        {
            var backendType = SanitizeName(options.Backend.Type);
            sb.AppendLine();
            sb.AppendLine($"  backend \"{EscapeHclString(backendType)}\" {{");

            foreach (var (key, value) in options.Backend.Settings)
            {
                if (!IsValidIdentifier(key))
                    continue;

                sb.AppendLine($"    {key} = \"{EscapeHclString(value ?? string.Empty)}\"");
            }

            sb.AppendLine("  }");
        }

        sb.AppendLine("}");
        return sb.ToString().TrimEnd();
    }

    // --- Private Helper Methods ---

    private static bool IsDependencyEdge(DesignEdge edge)
        => string.Equals(edge.EdgeType, DependencyEdgeType, StringComparison.OrdinalIgnoreCase);

    private Dictionary<string, JsonElement> DeserializeConfig(string configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson) || configJson == "{}")
            return new Dictionary<string, JsonElement>();

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(configJson)
                ?? new Dictionary<string, JsonElement>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize ConfigJson: {Config}", configJson);
            return new Dictionary<string, JsonElement>();
        }
    }

    private static bool IsEmptyValue(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Null => true,
            JsonValueKind.Undefined => true,
            JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
            JsonValueKind.Array => value.GetArrayLength() == 0,
            JsonValueKind.Object => !value.EnumerateObject().Any(),
            _ => false
        };
    }

    private string? FormatHclValue(string key, JsonElement value, string indent)
    {
        // Special handling for tags
        if (key == "tags" && value.ValueKind == JsonValueKind.Object)
        {
            return FormatTagsBlock(value, indent);
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => $"\"{EscapeHclString(value.GetString()!)}\"",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Array => FormatArrayValue(value),
            JsonValueKind.Object => FormatObjectValue(value, indent),
            _ => null
        };
    }

    private string FormatTagsBlock(JsonElement tagsElement, string indent)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");

        foreach (var prop in tagsElement.EnumerateObject())
        {
            if (!IsValidIdentifier(prop.Name))
                continue;

            var tagValue = prop.Value.ValueKind == JsonValueKind.String
                ? prop.Value.GetString()!
                : prop.Value.GetRawText();
            sb.AppendLine($"{indent}  {prop.Name} = \"{EscapeHclString(tagValue)}\"");
        }

        sb.Append($"{indent}}}");
        return sb.ToString();
    }

    private static string FormatArrayValue(JsonElement arrayElement)
    {
        var items = new List<string>();
        foreach (var item in arrayElement.EnumerateArray())
        {
            var formatted = item.ValueKind switch
            {
                JsonValueKind.String => $"\"{EscapeHclString(item.GetString()!)}\"",
                JsonValueKind.Number => item.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => item.GetRawText()
            };
            items.Add(formatted);
        }
        return $"[{string.Join(", ", items)}]";
    }

    private string FormatObjectValue(JsonElement objElement, string indent)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");

        foreach (var prop in objElement.EnumerateObject())
        {
            if (!IsValidIdentifier(prop.Name))
                continue;

            var val = prop.Value.ValueKind == JsonValueKind.String
                ? $"\"{EscapeHclString(prop.Value.GetString()!)}\""
                : prop.Value.GetRawText();
            sb.AppendLine($"{indent}  {prop.Name} = {val}");
        }

        sb.Append($"{indent}}}");
        return sb.ToString();
    }

    private List<string> ResolveEdgeReferences(
        DesignNode sourceNode,
        List<DesignEdge> outgoingEdges,
        List<DesignNode> allNodes,
        HashSet<string> setAttributes)
    {
        var lines = new List<string>();

        // Group edges by target type to handle list attributes (e.g., multiple subnets for LB)
        var edgesByTargetType = outgoingEdges
            .Select(e => new { Edge = e, TargetNode = allNodes.FirstOrDefault(n => n.Id == e.TargetNodeId) })
            .Where(x => x.TargetNode != null)
            .GroupBy(x => x.TargetNode!.ResourceType);

        foreach (var group in edgesByTargetType)
        {
            var targetType = group.Key;
            var key = (sourceNode.ResourceType, targetType);

            if (!_referenceMappings.TryGetValue(key, out var mapping))
            {
                _logger.LogDebug(
                    "No reference mapping for {Source} -> {Target}",
                    sourceNode.ResourceType, targetType);
                continue;
            }

            // Skip if already set from config
            if (setAttributes.Contains(mapping.Attribute))
                continue;

            var targetNodes = group.Select(g => g.TargetNode!).ToList();

            switch (mapping.Style)
            {
                case ReferenceStyle.Direct:
                    var targetNode = targetNodes.First();
                    lines.Add($"{mapping.Attribute} = {mapping.ReferenceType}.{SanitizeName(targetNode.TerraformName)}.{mapping.ReferenceAttribute}");
                    setAttributes.Add(mapping.Attribute);
                    break;

                case ReferenceStyle.List:
                    var refs = targetNodes
                        .Select(t => $"{mapping.ReferenceType}.{SanitizeName(t.TerraformName)}.{mapping.ReferenceAttribute}")
                        .ToList();
                    lines.Add($"{mapping.Attribute} = [{string.Join(", ", refs)}]");
                    setAttributes.Add(mapping.Attribute);
                    break;

                case ReferenceStyle.Route:
                    // Route references are generated as separate resources in GenerateAdditionalResources
                    break;

                case ReferenceStyle.SubnetGroup:
                    // Subnet group is generated as a separate resource in GenerateAdditionalResources
                    var sgName = $"{SanitizeName(sourceNode.TerraformName)}_subnet_group";
                    lines.Add($"{mapping.Attribute} = aws_db_subnet_group.{sgName}.name");
                    setAttributes.Add(mapping.Attribute);
                    break;

                case ReferenceStyle.EventSourceMapping:
                    // Event source mapping is generated as a separate resource
                    break;
            }
        }

        return lines;
    }

    private List<string> ResolveParentReference(
        DesignNode node,
        DesignNode parentNode,
        HashSet<string> setAttributes)
    {
        var lines = new List<string>();
        var parentName = SanitizeName(parentNode.TerraformName);

        switch (parentNode.ResourceType)
        {
            case "aws_vpc" when !setAttributes.Contains("vpc_id"):
                lines.Add($"vpc_id = aws_vpc.{parentName}.id");
                setAttributes.Add("vpc_id");
                break;

            case "aws_subnet" when !setAttributes.Contains("subnet_id"):
                lines.Add($"subnet_id = aws_subnet.{parentName}.id");
                setAttributes.Add("subnet_id");
                break;
        }

        return lines;
    }

    private string GenerateAdditionalResources(List<DesignNode> nodes, List<DesignEdge> edges)
    {
        var sb = new StringBuilder();

        foreach (var edge in edges)
        {
            // Dependency edges never synthesize additional reference resources.
            if (IsDependencyEdge(edge))
                continue;

            var sourceNode = nodes.FirstOrDefault(n => n.Id == edge.SourceNodeId);
            var targetNode = nodes.FirstOrDefault(n => n.Id == edge.TargetNodeId);

            if (sourceNode == null || targetNode == null)
                continue;

            var key = (sourceNode.ResourceType, targetNode.ResourceType);

            if (!_referenceMappings.TryGetValue(key, out var mapping))
                continue;

            switch (mapping.Style)
            {
                case ReferenceStyle.Route:
                    sb.AppendLine(GenerateRouteResource(sourceNode, targetNode, mapping));
                    sb.AppendLine();
                    break;

                case ReferenceStyle.SubnetGroup:
                    var subnetNodes = edges
                        .Where(e => e.SourceNodeId == sourceNode.Id && !IsDependencyEdge(e))
                        .Select(e => nodes.FirstOrDefault(n => n.Id == e.TargetNodeId))
                        .Where(n => n?.ResourceType == "aws_subnet")
                        .ToList();

                    if (subnetNodes.Count > 0)
                    {
                        sb.AppendLine(GenerateDbSubnetGroup(sourceNode, subnetNodes!));
                        sb.AppendLine();
                    }
                    break;

                case ReferenceStyle.EventSourceMapping:
                    sb.AppendLine(GenerateEventSourceMapping(sourceNode, targetNode));
                    sb.AppendLine();
                    break;
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string GenerateRouteResource(DesignNode routeTableNode, DesignNode gatewayNode, ReferenceMapping mapping)
    {
        var routeTableName = SanitizeName(routeTableNode.TerraformName);
        var gatewayName = SanitizeName(gatewayNode.TerraformName);
        var routeName = $"{routeTableName}_{gatewayName}_route";
        var sb = new StringBuilder();
        sb.AppendLine($"resource \"aws_route\" \"{routeName}\" {{");
        sb.AppendLine($"  route_table_id         = aws_route_table.{routeTableName}.id");
        sb.AppendLine($"  destination_cidr_block = \"0.0.0.0/0\"");

        if (gatewayNode.ResourceType == "aws_internet_gateway")
        {
            sb.AppendLine($"  gateway_id = aws_internet_gateway.{gatewayName}.id");
        }
        else if (gatewayNode.ResourceType == "aws_nat_gateway")
        {
            sb.AppendLine($"  nat_gateway_id = aws_nat_gateway.{gatewayName}.id");
        }

        sb.AppendLine("}");
        return sb.ToString().TrimEnd();
    }

    private static string GenerateDbSubnetGroup(DesignNode dbNode, List<DesignNode> subnetNodes)
    {
        var groupName = $"{SanitizeName(dbNode.TerraformName)}_subnet_group";
        var sb = new StringBuilder();
        sb.AppendLine($"resource \"aws_db_subnet_group\" \"{groupName}\" {{");
        sb.AppendLine($"  name = \"{groupName}\"");

        var subnetRefs = subnetNodes
            .Select(s => $"aws_subnet.{SanitizeName(s.TerraformName)}.id")
            .ToList();
        sb.AppendLine($"  subnet_ids = [{string.Join(", ", subnetRefs)}]");
        sb.AppendLine();
        sb.AppendLine("  tags = {");
        sb.AppendLine($"    Name = \"{groupName}\"");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString().TrimEnd();
    }

    private static string GenerateEventSourceMapping(DesignNode lambdaNode, DesignNode sqsNode)
    {
        var lambdaName = SanitizeName(lambdaNode.TerraformName);
        var sqsName = SanitizeName(sqsNode.TerraformName);
        var mappingName = $"{lambdaName}_{sqsName}_mapping";
        var sb = new StringBuilder();
        sb.AppendLine($"resource \"aws_lambda_event_source_mapping\" \"{mappingName}\" {{");
        sb.AppendLine($"  event_source_arn = aws_sqs_queue.{sqsName}.arn");
        sb.AppendLine($"  function_name    = aws_lambda_function.{lambdaName}.arn");
        sb.AppendLine($"  batch_size       = 10");
        sb.AppendLine("}");
        return sb.ToString().TrimEnd();
    }

    private List<string> ValidateNodeConfig(DesignNode node)
    {
        var warnings = new List<string>();
        var schema = _schemaProvider.GetSchema(node.ResourceType);

        if (schema == null)
        {
            warnings.Add($"No schema found for resource type '{node.ResourceType}' (node: {node.Label}).");
            return warnings;
        }

        var config = DeserializeConfig(node.ConfigJson);
        var requiredProps = schema.Properties.Where(p => p.Required).ToList();

        foreach (var prop in requiredProps)
        {
            var hasValue = config.TryGetValue(prop.Name, out var value) && !IsEmptyValue(value);
            // Sensitive and IsVariable properties are resolved through generated variables.
            var isResolvedByVariable = prop.IsVariable || prop.Sensitive;

            if (!hasValue && !isResolvedByVariable)
            {
                if (prop.DefaultValue != null)
                {
                    // Has a default, just note it
                    _logger.LogDebug(
                        "Using default value for {Property} on {Node}",
                        prop.Name, node.Label);
                }
                else
                {
                    warnings.Add(
                        $"Required property '{prop.Name}' is missing on resource '{node.Label}' ({node.ResourceType}.{node.TerraformName}).");
                }
            }
        }

        return warnings;
    }

    private static string? ExtractRegionFromNodes(List<DesignNode> nodes)
    {
        // Try to find a region in any node's config (some resources like provider have region)
        foreach (var node in nodes)
        {
            if (string.IsNullOrWhiteSpace(node.ConfigJson) || node.ConfigJson == "{}")
                continue;

            try
            {
                var config = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(node.ConfigJson);
                if (config != null && config.TryGetValue("region", out var regionValue)
                    && regionValue.ValueKind == JsonValueKind.String)
                {
                    var region = regionValue.GetString();
                    if (!string.IsNullOrWhiteSpace(region))
                        return region;
                }
            }
            catch
            {
                // Skip invalid JSON
            }
        }

        return null;
    }

    private static string MapPropertyTypeToTerraformType(string propertyType)
    {
        return propertyType.ToLowerInvariant() switch
        {
            "number" => "number",
            "bool" => "bool",
            "list" => "list(string)",
            "tags" => "map(string)",
            _ => "string" // string, select, etc.
        };
    }

    private static string? FormatVariableDefault(JsonElement value, string propertyType)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => $"\"{EscapeHclString(value.GetString()!)}\"",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static string EscapeHclString(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t")
            // Neutralize interpolation/directive markers so user values can't inject expressions.
            .Replace("${", "$${")
            .Replace("%{", "%%{");
    }

    /// <summary>
    /// Sanitizes a value used as a Terraform identifier (resource name/type). Invalid characters
    /// are replaced with underscores and a leading letter/underscore is guaranteed, so user-supplied
    /// names can never break out of their block header. Terraform identifiers permit letters, digits,
    /// underscores, and hyphens.
    /// </summary>
    private static string SanitizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "unnamed";

        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
                sb.Append(ch);
            else
                sb.Append('_');
        }

        var result = sb.ToString();
        if (result.Length == 0 || !(char.IsLetter(result[0]) || result[0] == '_'))
            result = "r_" + result;

        return result;
    }

    /// <summary>
    /// True when <paramref name="key"/> is a safe attribute/argument identifier
    /// (<c>^[A-Za-z_][A-Za-z0-9_-]*$</c>). Used to reject config keys that could inject
    /// arbitrary HCL structure.
    /// </summary>
    private static bool IsValidIdentifier(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return false;

        if (!(char.IsLetter(key[0]) || key[0] == '_'))
            return false;

        foreach (var ch in key)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-'))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Normalizes generated HCL to canonical <c>terraform fmt</c> form: two-space indentation
    /// per nesting level, aligned <c>=</c> across consecutive arguments, no trailing whitespace,
    /// and a single trailing newline. This makes generation output <c>terraform fmt</c>-stable
    /// (AC 7.6, design Property 18).
    /// </summary>
    private string Normalize(string content)
        => _formatter.Format(content);

    // --- Internal Types ---

    private enum ReferenceStyle
    {
        Direct,        // attribute = resource.name.id
        List,          // attribute = [resource.name.id, ...]
        Route,         // Generates a separate aws_route resource
        SubnetGroup,   // Generates a separate aws_db_subnet_group resource
        EventSourceMapping // Generates a separate aws_lambda_event_source_mapping resource
    }

    private record ReferenceMapping(
        string Attribute,
        string ReferenceType,
        string ReferenceAttribute,
        ReferenceStyle Style);
}

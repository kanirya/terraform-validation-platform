using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Maps Terraform HCL to a design (the reverse of <see cref="HclGenerator"/>). Parses the input with
/// <see cref="HclParser"/>, turns each <c>resource</c> block into a <see cref="DesignNode"/>, and turns
/// attribute interpolations and <c>depends_on</c> entries into <see cref="DesignEdge"/>s. Resource types
/// with no matching <see cref="ResourceSchema"/> are preserved as generic nodes flagged unrecognized.
/// A syntactically invalid document aborts the import with a located <see cref="ParseError"/> and yields
/// no nodes or edges (Requirements 8.1–8.5).
/// </summary>
public sealed class TerraformImporter : ITerraformImporter
{
    private readonly IResourceSchemaProvider _schemaProvider;
    private readonly IHclGenerator _generator;
    private readonly ILogger<TerraformImporter> _logger;

    /// <summary>
    /// Reserved <see cref="DesignNode.ConfigJson"/> key set to <c>true</c> on nodes imported from a
    /// resource type that has no matching schema, so downstream consumers can flag them (AC 8.4).
    /// </summary>
    public const string UnrecognizedMarkerKey = "__unrecognized";

    public TerraformImporter(
        IResourceSchemaProvider schemaProvider,
        IHclGenerator generator,
        ILogger<TerraformImporter> logger)
    {
        _schemaProvider = schemaProvider;
        _generator = generator;
        _logger = logger;
    }

    public ImportResult Import(string hcl)
    {
        HclBody body;
        try
        {
            body = HclParser.Parse(hcl);
        }
        catch (HclParseException ex)
        {
            // AC 8.5: abort with a located error and produce no partial state.
            _logger.LogInformation(
                "Terraform import aborted due to a syntax error at line {Line}, column {Column}: {Message}",
                ex.Line, ex.Column, ex.Message);
            return ImportResult.Failed(new ParseError(ex.Message, ex.Line, ex.Column));
        }

        var nodes = new List<DesignNode>();
        var edges = new List<DesignEdge>();
        var warnings = new List<ImportWarning>();

        // First pass: create one node per resource block and index it by (type, name) so that a
        // later pass can resolve interpolations/depends_on to concrete target nodes.
        var resourceBlocks = body.Items
            .OfType<HclBlock>()
            .Where(b => string.Equals(b.Type, "resource", StringComparison.Ordinal) && b.Labels.Count >= 2)
            .ToList();

        var nodesByKey = new Dictionary<(string Type, string Name), DesignNode>();
        var blockByNode = new Dictionary<DesignNode, HclBlock>();

        foreach (var block in resourceBlocks)
        {
            var resourceType = block.Labels[0];
            var resourceName = block.Labels[1];
            var designId = Guid.Empty;

            var node = new DesignNode
            {
                Id = Guid.NewGuid(),
                DesignId = designId,
                ResourceType = resourceType,
                Label = resourceName,
                TerraformName = resourceName,
                ConfigJson = "{}",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            nodes.Add(node);
            blockByNode[node] = block;

            // Last-writer-wins on duplicate resource addresses (invalid Terraform, but be lenient).
            nodesByKey[(resourceType, resourceName)] = node;

            if (_schemaProvider.GetSchema(resourceType) is null)
            {
                warnings.Add(new ImportWarning(
                    $"Resource type '{resourceType}' has no matching schema; imported as an unrecognized generic node.",
                    resourceType,
                    resourceName));
            }
        }

        // Second pass: build each node's config and resolve edges.
        foreach (var node in nodes)
        {
            var block = blockByNode[node];
            var isRecognized = _schemaProvider.GetSchema(node.ResourceType) is not null;
            var config = new Dictionary<string, object?>();

            foreach (var item in block.Body.Items)
            {
                switch (item)
                {
                    case HclAttribute attr when string.Equals(attr.Name, "depends_on", StringComparison.Ordinal):
                        AddDependencyEdges(node, attr.Value, nodesByKey, edges);
                        break;

                    case HclAttribute attr:
                        MapAttribute(node, attr.Name, attr.Value, nodesByKey, edges, config);
                        break;

                    case HclBlock nested:
                        // Nested blocks (e.g. ingress { ... }) are captured into config as objects;
                        // repeated same-named blocks accumulate into a list.
                        AddNestedBlock(config, nested);
                        break;
                }
            }

            if (!isRecognized)
            {
                config[UnrecognizedMarkerKey] = true;
            }

            node.ConfigJson = JsonSerializer.Serialize(config);
        }

        _logger.LogInformation(
            "Imported Terraform: {NodeCount} nodes, {EdgeCount} edges, {WarningCount} warnings",
            nodes.Count, edges.Count, warnings.Count);

        return new ImportResult(nodes, edges, warnings, null);
    }

    /// <summary>
    /// Produces a single canonical HCL document for the supplied design (Requirement 8.8). The design
    /// is rendered through <see cref="IHclGenerator"/> in consolidated single-file mode, which already
    /// emits <c>terraform fmt</c>-stable output (Property 18), so the result is idempotent under
    /// re-formatting and its <c>resource</c> blocks round-trip through <see cref="Import"/>.
    /// </summary>
    public string PrettyPrint(List<DesignNode> nodes, List<DesignEdge> edges)
    {
        nodes ??= new List<DesignNode>();
        edges ??= new List<DesignEdge>();

        // Consolidated output keeps everything in a single document keyed as "main.tf", which is the
        // canonical, re-importable representation the pretty-printer contract promises.
        var result = _generator.Generate(nodes, edges, new HclGenerationOptions(SeparateFiles: false));

        var content = result.Files.TryGetValue("main.tf", out var mainTf)
            ? mainTf
            : string.Concat(result.Files.Values);

        _logger.LogInformation(
            "Pretty-printed {NodeCount} nodes / {EdgeCount} edges into {Length} chars of canonical HCL",
            nodes.Count, edges.Count, content.Length);

        return content;
    }

    /// <summary>
    /// Maps a single attribute onto either a config value or one/more reference edges. An attribute
    /// whose value is a bare traversal (or list of traversals) that resolves to another resource in
    /// the document becomes a reference edge from this node to the referenced node (AC 8.2); anything
    /// else becomes a literal config value.
    /// </summary>
    private void MapAttribute(
        DesignNode node,
        string name,
        HclExpr value,
        IReadOnlyDictionary<(string, string), DesignNode> nodesByKey,
        List<DesignEdge> edges,
        Dictionary<string, object?> config)
    {
        switch (value)
        {
            case HclTraversalExpr traversal when TryResolveTarget(traversal, nodesByKey, out var target):
                AddReferenceEdge(node, target!, edges);
                return;

            case HclListExpr list when list.Items.Count > 0 && list.Items.All(i => i is HclTraversalExpr):
            {
                var resolvedAny = false;
                foreach (var itemExpr in list.Items.Cast<HclTraversalExpr>())
                {
                    if (TryResolveTarget(itemExpr, nodesByKey, out var target))
                    {
                        AddReferenceEdge(node, target!, edges);
                        resolvedAny = true;
                    }
                }

                // A list of resource references maps entirely to edges; only fall through to a literal
                // when none of the entries referenced a known resource.
                if (resolvedAny)
                    return;
                break;
            }
        }

        config[name] = ToConfigValue(value);
    }

    /// <summary>Creates dependency edges from a <c>depends_on = [type.name, ...]</c> attribute (AC 8.3).</summary>
    private void AddDependencyEdges(
        DesignNode node,
        HclExpr value,
        IReadOnlyDictionary<(string, string), DesignNode> nodesByKey,
        List<DesignEdge> edges)
    {
        IEnumerable<HclExpr> entries = value switch
        {
            HclListExpr list => list.Items,
            _ => new[] { value }
        };

        foreach (var entry in entries)
        {
            if (entry is HclTraversalExpr traversal && TryResolveTarget(traversal, nodesByKey, out var target))
            {
                AddDependencyEdge(node, target!, edges);
            }
        }
    }

    /// <summary>
    /// Resolves a traversal to a resource node when its first two segments name a resource in the
    /// document (e.g. <c>aws_vpc.main.id</c> -&gt; the <c>aws_vpc</c>/<c>main</c> node). Traversals
    /// rooted at <c>var</c>, <c>local</c>, <c>data</c>, <c>module</c> etc. do not resolve.
    /// </summary>
    private static bool TryResolveTarget(
        HclTraversalExpr traversal,
        IReadOnlyDictionary<(string, string), DesignNode> nodesByKey,
        out DesignNode? target)
    {
        target = null;
        if (traversal.Parts.Count < 2)
            return false;

        return nodesByKey.TryGetValue((traversal.Parts[0], traversal.Parts[1]), out target);
    }

    private void AddReferenceEdge(DesignNode source, DesignNode target, List<DesignEdge> edges)
    {
        if (source.Id == target.Id)
            return; // no self references

        if (edges.Any(e => e.SourceNodeId == source.Id
                           && e.TargetNodeId == target.Id
                           && string.Equals(e.EdgeType, DesignEdgeType.Reference, StringComparison.OrdinalIgnoreCase)))
            return; // dedupe

        edges.Add(new DesignEdge
        {
            Id = Guid.NewGuid(),
            DesignId = source.DesignId,
            SourceNodeId = source.Id,
            TargetNodeId = target.Id,
            EdgeType = DesignEdgeType.Reference,
            CreatedAt = DateTime.UtcNow
        });
    }

    private void AddDependencyEdge(DesignNode source, DesignNode target, List<DesignEdge> edges)
    {
        if (source.Id == target.Id)
            return;

        if (edges.Any(e => e.SourceNodeId == source.Id
                           && e.TargetNodeId == target.Id
                           && string.Equals(e.EdgeType, DesignEdgeType.Dependency, StringComparison.OrdinalIgnoreCase)))
            return;

        edges.Add(new DesignEdge
        {
            Id = Guid.NewGuid(),
            DesignId = source.DesignId,
            SourceNodeId = source.Id,
            TargetNodeId = target.Id,
            EdgeType = DesignEdgeType.Dependency,
            CreatedAt = DateTime.UtcNow
        });
    }

    private static void AddNestedBlock(Dictionary<string, object?> config, HclBlock nested)
    {
        var obj = ObjectFromBody(nested.Body);

        if (config.TryGetValue(nested.Type, out var existing))
        {
            if (existing is List<object?> list)
            {
                list.Add(obj);
            }
            else
            {
                config[nested.Type] = new List<object?> { existing, obj };
            }
        }
        else
        {
            config[nested.Type] = obj;
        }
    }

    private static Dictionary<string, object?> ObjectFromBody(HclBody body)
    {
        var map = new Dictionary<string, object?>();
        foreach (var item in body.Items)
        {
            switch (item)
            {
                case HclAttribute attr:
                    map[attr.Name] = ToConfigValue(attr.Value);
                    break;
                case HclBlock nested:
                    AddNestedBlock(map, nested);
                    break;
            }
        }

        return map;
    }

    /// <summary>Converts a parsed HCL expression into a JSON-serializable config value.</summary>
    private static object? ToConfigValue(HclExpr expr)
    {
        switch (expr)
        {
            case HclStringExpr s:
                return s.Value;

            case HclBoolExpr b:
                return b.Value;

            case HclNullExpr:
                return null;

            case HclNumberExpr n:
                if (long.TryParse(n.Raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l))
                    return l;
                if (double.TryParse(n.Raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                    return d;
                return n.Raw;

            case HclListExpr list:
                return list.Items.Select(ToConfigValue).ToList();

            case HclObjectExpr obj:
            {
                var map = new Dictionary<string, object?>();
                foreach (var entry in obj.Entries)
                    map[entry.Key] = ToConfigValue(entry.Value);
                return map;
            }

            case HclTraversalExpr traversal:
                // A traversal that did not resolve to a resource (var.x, data.y.z, ...) is preserved
                // verbatim so the raw configuration is not lost.
                return traversal.Raw;

            case HclRawExpr raw:
                return raw.Text;

            default:
                return null;
        }
    }
}

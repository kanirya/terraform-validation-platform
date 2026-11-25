using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IHclGenerator
{
    GeneratedTerraformResult Generate(List<DesignNode> nodes, List<DesignEdge> edges);
    GeneratedTerraformResult Generate(List<DesignNode> nodes, List<DesignEdge> edges, HclGenerationOptions options);

    /// <summary>
    /// Renders the HCL for a single node exactly as it appears within the full generated output.
    /// The returned block is identical to that node's <c>resource</c> block produced by
    /// <see cref="Generate(List{DesignNode}, List{DesignEdge})"/>, including edge-derived
    /// references and <c>terraform fmt</c>-equivalent formatting. (AC 7.8)
    /// </summary>
    /// <param name="node">The node to render.</param>
    /// <param name="edges">All edges in the design; incident edges are resolved internally.</param>
    /// <param name="allNodes">All nodes in the design, used to resolve reference/dependency targets.</param>
    string GenerateForNode(DesignNode node, List<DesignEdge> edges, List<DesignNode> allNodes);

    string GenerateResourceBlock(DesignNode node, List<DesignEdge> relatedEdges, List<DesignNode> allNodes);
    string GenerateVariablesFile(List<DesignNode> nodes);
    string GenerateOutputsFile(List<DesignNode> nodes);
    string GenerateProviderBlock(string region);
}

/// <summary>
/// Options that control how a design is rendered to Terraform HCL.
/// </summary>
/// <param name="AsModule">
/// When true, emit the design as a reusable Terraform module: declare inputs/outputs,
/// omit the root <c>provider</c> and any remote <c>backend</c> block (those belong to the caller).
/// </param>
/// <param name="Backend">Optional remote backend configuration emitted into <c>terraform.tf</c>.</param>
/// <param name="SeparateFiles">
/// When true (default), split output into main/variables/outputs/providers/terraform files.
/// When false, emit a single consolidated <c>main.tf</c>.
/// </param>
public record HclGenerationOptions(
    bool AsModule = false,
    BackendConfig? Backend = null,
    bool SeparateFiles = true)
{
    public static HclGenerationOptions Default { get; } = new();
}

/// <summary>
/// Remote backend configuration for the generated <c>terraform { backend "..." { } }</c> block.
/// </summary>
/// <param name="Type">Backend type, e.g. <c>s3</c>, <c>remote</c>, <c>local</c>.</param>
/// <param name="Settings">Backend key/value settings (bucket, key, region, ...).</param>
public record BackendConfig(
    string Type,
    Dictionary<string, string> Settings);

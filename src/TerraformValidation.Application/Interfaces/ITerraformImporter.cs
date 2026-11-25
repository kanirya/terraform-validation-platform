using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Parses Terraform HCL back into a design (the reverse direction of <see cref="IHclGenerator"/>).
/// Each <c>resource</c> block becomes a <see cref="DesignNode"/>; attribute interpolations and
/// <c>depends_on</c> entries become <see cref="DesignEdge"/>s. Resource types without a matching
/// schema are preserved as generic nodes flagged unrecognized. Syntactically invalid HCL aborts
/// the import with a located <see cref="ParseError"/> and produces no nodes or edges.
/// (Requirements 8.1, 8.2, 8.3, 8.4, 8.5)
/// </summary>
public interface ITerraformImporter
{
    /// <summary>
    /// Imports the supplied Terraform HCL. On success, returns the mapped nodes/edges and any
    /// warnings (e.g. unrecognized resource types). On a syntax error, returns a result whose
    /// <see cref="ImportResult.Error"/> is non-null and whose node/edge collections are empty.
    /// </summary>
    ImportResult Import(string hcl);

    /// <summary>
    /// Formats a design's Terraform representation into a single canonical HCL document. The output
    /// is <c>terraform fmt</c>-stable and contains valid <c>resource</c> blocks, so feeding it back
    /// through <see cref="Import"/> yields an equivalent design. (Requirement 8.8)
    /// </summary>
    /// <param name="nodes">The design nodes to render.</param>
    /// <param name="edges">The design edges used to resolve references and dependencies.</param>
    /// <returns>Canonical HCL as a single consolidated document.</returns>
    string PrettyPrint(List<DesignNode> nodes, List<DesignEdge> edges);
}

/// <summary>
/// The outcome of an import. When <see cref="Error"/> is non-null the import was aborted and no
/// partial state is produced (<see cref="Nodes"/> and <see cref="Edges"/> are empty).
/// </summary>
/// <param name="Nodes">Design nodes produced from <c>resource</c> blocks.</param>
/// <param name="Edges">Reference and dependency edges produced from interpolations / <c>depends_on</c>.</param>
/// <param name="Warnings">Non-fatal import diagnostics (e.g. unrecognized resource types).</param>
/// <param name="Error">A located parse error, or <c>null</c> when parsing succeeded.</param>
public record ImportResult(
    List<DesignNode> Nodes,
    List<DesignEdge> Edges,
    List<ImportWarning> Warnings,
    ParseError? Error)
{
    /// <summary>True when the import parsed successfully (no <see cref="Error"/>).</summary>
    public bool Success => Error is null;

    /// <summary>An empty, successful result.</summary>
    public static ImportResult Empty() => new(new(), new(), new(), null);

    /// <summary>A failed result carrying the parse error and no partial state.</summary>
    public static ImportResult Failed(ParseError error) => new(new(), new(), new(), error);
}

/// <summary>
/// A non-fatal diagnostic emitted during import.
/// </summary>
/// <param name="Message">Human-readable description of the warning.</param>
/// <param name="ResourceType">The resource type the warning relates to, if any.</param>
/// <param name="TerraformName">The Terraform resource name the warning relates to, if any.</param>
public record ImportWarning(
    string Message,
    string? ResourceType = null,
    string? TerraformName = null);

/// <summary>
/// A located syntax error describing why an import was aborted (AC 8.5).
/// </summary>
/// <param name="Message">Human-readable description of the failure.</param>
/// <param name="Line">1-based line number where parsing failed.</param>
/// <param name="Column">1-based column number where parsing failed.</param>
public record ParseError(string Message, int Line, int Column)
{
    public override string ToString() => $"Parse error at line {Line}, column {Column}: {Message}";
}

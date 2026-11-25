namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Normalizes HCL text so that it is byte-for-byte equivalent to the output of
/// <c>terraform fmt</c>. The formatter is idempotent: formatting already-formatted
/// output produces identical text. (Requirement 7.6, design Property 18)
/// </summary>
public interface ITerraformFormatter
{
    /// <summary>
    /// Returns the canonical <c>terraform fmt</c> form of the supplied HCL.
    /// Normalizes indentation (two spaces per nesting level), vertically aligns the
    /// <c>=</c> in consecutive one-line arguments, strips trailing whitespace,
    /// collapses redundant blank lines, and terminates with a single newline.
    /// </summary>
    string Format(string hcl);
}

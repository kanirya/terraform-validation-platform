namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// A single <c>terraform validate</c> diagnostic mapped to the exact frontend <c>Diagnostic</c>
/// contract consumed by the editor's Problems panel (Requirements 19.2, 19.4). Terraform ranges
/// are 1-based; <see cref="Line"/>/<see cref="Column"/> alias the range start
/// (<see cref="StartLineNumber"/>/<see cref="StartColumn"/>).
/// </summary>
public sealed record ValidateDiagnostic(
    string Uri,
    string Path,
    string Severity,
    string Message,
    string? Source,
    int Line,
    int Column,
    int StartLineNumber,
    int StartColumn,
    int EndLineNumber,
    int EndColumn);

/// <summary>
/// The outcome of running <c>terraform validate -json</c> for a workspace. When validate runs,
/// <see cref="Success"/> is <c>true</c> and <see cref="Diagnostics"/> carries the (possibly empty)
/// set of diagnostics (Requirement 19.4). When validate cannot run, <see cref="Success"/> is
/// <c>false</c> and <see cref="Error"/> carries a typed error message rather than malformed
/// diagnostics (Requirement 19.5).
/// </summary>
public sealed record ValidateResult(
    bool Success,
    IReadOnlyList<ValidateDiagnostic> Diagnostics,
    string? Error)
{
    /// <summary>Validate ran and reported no problems (Requirement 19.4).</summary>
    public static ValidateResult Clean() =>
        new(true, Array.Empty<ValidateDiagnostic>(), null);

    /// <summary>Validate ran and produced the given diagnostics.</summary>
    public static ValidateResult FromDiagnostics(IReadOnlyList<ValidateDiagnostic> diagnostics) =>
        new(true, diagnostics, null);

    /// <summary>Validate could not run; surfaces a typed error, never malformed diagnostics (Requirement 19.5).</summary>
    public static ValidateResult Failed(string error) =>
        new(false, Array.Empty<ValidateDiagnostic>(), error);
}

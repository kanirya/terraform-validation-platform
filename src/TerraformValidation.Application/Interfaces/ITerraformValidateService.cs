namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Runs <c>terraform validate -json</c> in the resolved (confined) workspace directory and maps
/// diagnostics to the frontend <c>Diagnostic</c> shape. Returns an empty diagnostic set when the
/// configuration is clean, and a typed error result (never malformed diagnostics) when validate
/// cannot run (Requirements 19.1, 19.2, 19.4, 19.5).
/// </summary>
public interface ITerraformValidateService
{
    /// <summary>
    /// Validates the given workspace and returns the diagnostics or a typed error result.
    /// </summary>
    Task<ValidateResult> ValidateAsync(Guid workspaceId, CancellationToken ct);
}

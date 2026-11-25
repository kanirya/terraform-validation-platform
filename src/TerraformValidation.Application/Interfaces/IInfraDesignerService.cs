using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IInfraDesignerService
{
    Task<InfraDesign> CreateDesignAsync(Guid orgId, Guid userId, string name, string? description, Guid? workspaceId, CancellationToken ct = default);
    Task<InfraDesign?> GetDesignAsync(Guid designId, CancellationToken ct = default);
    Task<List<InfraDesign>> ListDesignsAsync(Guid orgId, int offset = 0, int limit = 50, CancellationToken ct = default);
    Task UpdateDesignAsync(Guid designId, string name, string? description, string canvasJson, List<DesignNode> nodes, List<DesignEdge> edges, CancellationToken ct = default);
    Task DeleteDesignAsync(Guid designId, CancellationToken ct = default);
    Task<DesignValidationResult> ValidateDesignAsync(Guid designId, CancellationToken ct = default);
    Task<GeneratedTerraformResult> GenerateTerraformAsync(Guid designId, CancellationToken ct = default);
    Task ExportToDirectoryAsync(Guid designId, string targetPath, CancellationToken ct = default);
    Task ExportToWorkspaceAsync(Guid designId, Guid workspaceId, CancellationToken ct = default);
}

public record DesignValidationResult(
    bool IsValid,
    List<DesignValidationError> Errors,
    List<DesignValidationWarning> Warnings);

public record DesignValidationError(string NodeId, string Field, string Message);
public record DesignValidationWarning(string NodeId, string Message);

public record GeneratedTerraformResult(
    Dictionary<string, string> Files, // filename -> content
    List<string> Warnings);

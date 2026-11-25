using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public sealed partial class InfraDesignerService : IInfraDesignerService
{
    private readonly IInfraDesignRepository _designRepository;
    private readonly IHclGenerator _hclGenerator;
    private readonly IResourceSchemaProvider _schemaProvider;
    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<InfraDesignerService> _logger;

    private static readonly Regex TerraformNameRegex = TerraformNamePattern();

    public InfraDesignerService(
        IInfraDesignRepository designRepository,
        IHclGenerator hclGenerator,
        IResourceSchemaProvider schemaProvider,
        IWorkspaceRepository workspaceRepository,
        IAuditLogger auditLogger,
        ILogger<InfraDesignerService> logger)
    {
        _designRepository = designRepository ?? throw new ArgumentNullException(nameof(designRepository));
        _hclGenerator = hclGenerator ?? throw new ArgumentNullException(nameof(hclGenerator));
        _schemaProvider = schemaProvider ?? throw new ArgumentNullException(nameof(schemaProvider));
        _workspaceRepository = workspaceRepository ?? throw new ArgumentNullException(nameof(workspaceRepository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<InfraDesign> CreateDesignAsync(
        Guid orgId,
        Guid userId,
        string name,
        string? description,
        Guid? workspaceId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(name));

        _logger.LogInformation("Creating infrastructure design '{Name}' for org {OrgId} by user {UserId}",
            name, orgId, userId);

        var design = new InfraDesign
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            CreatedBy = userId,
            Name = name.Trim(),
            Description = description?.Trim(),
            WorkspaceId = workspaceId,
            Status = "draft",
            CanvasJson = "{}",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        var saved = await _designRepository.AddAsync(design, ct);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = userId.ToString(),
            Operation = "InfraDesign.Created",
            Outcome = "success",
            Details = new Dictionary<string, object> { ["message"] = $"Created infrastructure design '{name}' (ID: {saved.Id})" },
            Timestamp = DateTime.UtcNow
        }, ct);

        _logger.LogInformation("Infrastructure design '{DesignId}' created successfully", saved.Id);

        return saved;
    }

    public async Task<InfraDesign?> GetDesignAsync(Guid designId, CancellationToken ct = default)
    {
        _logger.LogDebug("Retrieving infrastructure design {DesignId}", designId);
        return await _designRepository.GetByIdWithGraphAsync(designId, ct);
    }

    public async Task<List<InfraDesign>> ListDesignsAsync(
        Guid orgId,
        int offset = 0,
        int limit = 50,
        CancellationToken ct = default)
    {
        if (offset < 0) offset = 0;
        if (limit is <= 0 or > 200) limit = 50;

        _logger.LogDebug("Listing infrastructure designs for org {OrgId} (offset={Offset}, limit={Limit})",
            orgId, offset, limit);

        return await _designRepository.GetByOrganizationAsync(orgId, offset, limit, ct);
    }

    public async Task UpdateDesignAsync(
        Guid designId,
        string name,
        string? description,
        string canvasJson,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(name));
        ArgumentNullException.ThrowIfNull(canvasJson, nameof(canvasJson));
        ArgumentNullException.ThrowIfNull(nodes, nameof(nodes));
        ArgumentNullException.ThrowIfNull(edges, nameof(edges));

        _logger.LogInformation("Updating infrastructure design {DesignId}", designId);

        var design = await _designRepository.GetByIdAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        design.Name = name.Trim();
        design.Description = description?.Trim();
        design.CanvasJson = canvasJson;
        design.UpdatedAt = DateTime.UtcNow;

        await _designRepository.UpdateAsync(design, ct);
        await _designRepository.SaveGraphAsync(designId, nodes, edges, ct);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            UserId = design.CreatedBy.ToString(),
            Operation = "InfraDesign.Updated",
            Outcome = "success",
            Details = new Dictionary<string, object> { ["message"] = $"Updated infrastructure design '{design.Name}' (ID: {designId})" },
            Timestamp = DateTime.UtcNow
        }, ct);

        _logger.LogInformation("Infrastructure design {DesignId} updated successfully", designId);
    }

    public async Task DeleteDesignAsync(Guid designId, CancellationToken ct = default)
    {
        _logger.LogInformation("Deleting infrastructure design {DesignId}", designId);

        var design = await _designRepository.GetByIdAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        await _designRepository.DeleteAsync(designId, ct);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            UserId = design.CreatedBy.ToString(),
            Operation = "InfraDesign.Deleted",
            Outcome = "success",
            Details = new Dictionary<string, object> { ["message"] = $"Deleted infrastructure design '{design.Name}' (ID: {designId})" },
            Timestamp = DateTime.UtcNow
        }, ct);

        _logger.LogInformation("Infrastructure design {DesignId} deleted successfully", designId);
    }

    public async Task<DesignValidationResult> ValidateDesignAsync(Guid designId, CancellationToken ct = default)
    {
        _logger.LogInformation("Validating infrastructure design {DesignId}", designId);

        var design = await _designRepository.GetByIdWithGraphAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var errors = new List<DesignValidationError>();
        var warnings = new List<DesignValidationWarning>();
        var nodes = design.Nodes?.ToList() ?? [];
        var edges = design.Edges?.ToList() ?? [];

        // Validate nodes
        var terraformNames = new HashSet<string>(StringComparer.Ordinal);
        var nodeIds = new HashSet<Guid>();

        foreach (var node in nodes)
        {
            nodeIds.Add(node.Id);

            // Validate TerraformName is present and valid
            if (string.IsNullOrWhiteSpace(node.TerraformName))
            {
                errors.Add(new DesignValidationError(node.Id.ToString(), "TerraformName", $"Node '{node.Label ?? node.Id.ToString()}' is missing a TerraformName."));
            }
            else if (!TerraformNameRegex.IsMatch(node.TerraformName))
            {
                errors.Add(new DesignValidationError(node.Id.ToString(), "TerraformName", $"Node '{node.Label ?? node.TerraformName}' has an invalid TerraformName '{node.TerraformName}'. Must match pattern: ^[a-z][a-z0-9_]*$"));
            }
            else if (!terraformNames.Add(node.TerraformName))
            {
                errors.Add(new DesignValidationError(node.Id.ToString(), "TerraformName", $"Duplicate TerraformName '{node.TerraformName}' found across nodes."));
            }

            // Validate required properties from schema
            var schema = _schemaProvider.GetSchema(node.ResourceType);
            if (schema is not null)
            {
                var configProperties = ParseConfigJson(node.ConfigJson);
                foreach (var prop in schema.Properties.Where(p => p.Required))
                {
                    if (!configProperties.Contains(prop.Name))
                    {
                        errors.Add(new DesignValidationError(node.Id.ToString(), prop.Name, $"Node '{node.TerraformName ?? node.Id.ToString()}' (type: {node.ResourceType}) is missing required property '{prop.Name}'."));
                    }
                }
            }
            else
            {
                warnings.Add(new DesignValidationWarning(node.Id.ToString(), $"No schema found for resource type '{node.ResourceType}' on node '{node.TerraformName ?? node.Id.ToString()}'."));
            }
        }

        // Validate edges
        foreach (var edge in edges)
        {
            if (!nodeIds.Contains(edge.SourceNodeId))
            {
                errors.Add(new DesignValidationError(edge.Id.ToString(), "SourceNodeId", $"Edge '{edge.Id}' references non-existent source node '{edge.SourceNodeId}'."));
            }

            if (!nodeIds.Contains(edge.TargetNodeId))
            {
                errors.Add(new DesignValidationError(edge.Id.ToString(), "TargetNodeId", $"Edge '{edge.Id}' references non-existent target node '{edge.TargetNodeId}'."));
            }

            // Validate edge source/target types are allowed
            var sourceNode = nodes.FirstOrDefault(n => n.Id == edge.SourceNodeId);
            var targetNode = nodes.FirstOrDefault(n => n.Id == edge.TargetNodeId);

            if (sourceNode is not null && targetNode is not null)
            {
                var sourceSchema = _schemaProvider.GetSchema(sourceNode.ResourceType);
                if (sourceSchema?.AllowedEdgeTargets is not null &&
                    sourceSchema.AllowedEdgeTargets.Count > 0 &&
                    !sourceSchema.AllowedEdgeTargets.Contains(targetNode.ResourceType))
                {
                    errors.Add(new DesignValidationError(edge.Id.ToString(), "EdgeType", $"Edge from '{sourceNode.TerraformName}' ({sourceNode.ResourceType}) to '{targetNode.TerraformName}' ({targetNode.ResourceType}) is not allowed. Permitted targets: {string.Join(", ", sourceSchema.AllowedEdgeTargets)}."));
                }
            }
        }

        var result = new DesignValidationResult(errors.Count == 0, errors, warnings);

        _logger.LogInformation("Validation of design {DesignId} completed. Valid={IsValid}, Errors={ErrorCount}, Warnings={WarningCount}",
            designId, result.IsValid, errors.Count, warnings.Count);

        return result;
    }

    public async Task<GeneratedTerraformResult> GenerateTerraformAsync(Guid designId, CancellationToken ct = default)
    {
        _logger.LogInformation("Generating Terraform for infrastructure design {DesignId}", designId);

        var design = await _designRepository.GetByIdWithGraphAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var nodes = design.Nodes?.ToList() ?? [];
        var edges = design.Edges?.ToList() ?? [];

        if (nodes.Count == 0)
        {
            throw new InvalidOperationException($"Infrastructure design '{designId}' has no nodes. Cannot generate Terraform.");
        }

        var result = _hclGenerator.Generate(nodes, edges);

        // Update design status
        design.Status = "validated";
        design.UpdatedAt = DateTime.UtcNow;
        await _designRepository.UpdateAsync(design, ct);

        _logger.LogInformation("Terraform generation for design {DesignId} completed. Files={FileCount}",
            designId, result.Files.Count);

        return result;
    }

    public async Task ExportToDirectoryAsync(Guid designId, string targetPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath, nameof(targetPath));

        _logger.LogInformation("Exporting infrastructure design {DesignId} to directory '{TargetPath}'",
            designId, targetPath);

        // Security validation
        ValidateExportPath(targetPath);

        // Generate Terraform
        var terraformResult = await GenerateTerraformAsync(designId, ct);

        // Ensure target directory exists
        if (!Directory.Exists(targetPath))
        {
            throw new DirectoryNotFoundException($"Target directory '{targetPath}' does not exist.");
        }

        // Create subdirectory for this design export
        var exportDir = Path.Combine(targetPath, $"design-{designId}");
        Directory.CreateDirectory(exportDir);

        // Write generated files
        foreach (var file in terraformResult.Files)
        {
            var filePath = Path.Combine(exportDir, file.Key);

            // Ensure the resolved file path is still within the export directory (defense in depth)
            var resolvedPath = Path.GetFullPath(filePath);
            var resolvedExportDir = Path.GetFullPath(exportDir);
            if (!resolvedPath.StartsWith(resolvedExportDir, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Generated file name '{file.Key}' would escape the export directory.");
            }

            await File.WriteAllTextAsync(filePath, file.Value, ct);
        }

        _logger.LogInformation("Successfully exported design {DesignId} to '{ExportDir}' ({FileCount} files)",
            designId, exportDir, terraformResult.Files.Count);
    }

    public async Task ExportToWorkspaceAsync(Guid designId, Guid workspaceId, CancellationToken ct = default)
    {
        _logger.LogInformation("Exporting infrastructure design {DesignId} to workspace {WorkspaceId}",
            designId, workspaceId);

        var workspace = await _workspaceRepository.GetByIdAsync(workspaceId, ct)
            ?? throw new InvalidOperationException($"Workspace '{workspaceId}' not found.");

        if (string.IsNullOrWhiteSpace(workspace.TerraformDirectoryPath))
        {
            throw new InvalidOperationException($"Workspace '{workspaceId}' does not have a configured Terraform directory path.");
        }

        await ExportToDirectoryAsync(designId, workspace.TerraformDirectoryPath, ct);

        _logger.LogInformation("Successfully exported design {DesignId} to workspace {WorkspaceId} at '{Path}'",
            designId, workspaceId, workspace.TerraformDirectoryPath);
    }

    private static void ValidateExportPath(string targetPath)
    {
        // Must be an absolute path
        if (!Path.IsPathRooted(targetPath))
        {
            throw new ArgumentException("Export path must be an absolute path.", nameof(targetPath));
        }

        // Must not contain path traversal segments
        if (targetPath.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("Export path must not contain '..' path traversal segments.", nameof(targetPath));
        }

        // Must exist as a directory
        if (!Directory.Exists(targetPath))
        {
            throw new DirectoryNotFoundException($"Export target directory '{targetPath}' does not exist.");
        }
    }

    private static HashSet<string> ParseConfigJson(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var properties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                properties.Add(property.Name);
            }
            return properties;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex TerraformNamePattern();
}

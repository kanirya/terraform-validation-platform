namespace TerraformValidation.Application.Interfaces;

public record MergedVariables(
    Dictionary<string, string> TerraformVariables,
    Dictionary<string, string> EnvironmentVariables,
    List<VariableSource> AuditSources,
    HashSet<string>? SensitiveKeys = null);

public record VariableSource(string Key, string SourceType, string SourceName);

public interface IVariableMerger
{
    Task<MergedVariables> MergeForRunAsync(Guid workspaceId, Guid orgId, CancellationToken ct = default);
}

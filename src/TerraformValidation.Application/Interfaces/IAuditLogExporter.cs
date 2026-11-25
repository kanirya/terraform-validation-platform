using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IAuditLogExporter
{
    Task QueueForExportAsync(AuditEntry entry, CancellationToken ct = default);
    Task<List<ExportDestination>> GetDestinationsAsync(Guid orgId, CancellationToken ct = default);
    Task<ExportDestination> ConfigureDestinationAsync(Guid orgId, ExportDestinationConfig config, CancellationToken ct = default);
    Task<ConnectivityResult> TestConnectivityAsync(ExportDestinationConfig config, CancellationToken ct = default);
    Task DeleteDestinationAsync(Guid destinationId, CancellationToken ct = default);
}

public interface IExportDestinationHandler
{
    string DestinationType { get; }
    Task<ConnectivityResult> TestConnectivityAsync(ExportDestination destination, CancellationToken ct = default);
    Task DeliverBatchAsync(ExportDestination destination, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default);
}

/// <summary>
/// Result of an export destination connectivity probe. A failed probe carries a human-readable
/// <see cref="ErrorMessage"/> so callers can surface the specific reason to the admin when a
/// configuration save is rejected (Requirement 22.7).
/// </summary>
public record ConnectivityResult(bool Success, string? ErrorMessage = null)
{
    public static ConnectivityResult Ok() => new(true, null);
    public static ConnectivityResult Fail(string errorMessage) => new(false, errorMessage);
}

public record ExportDestinationConfig(
    string DestinationType,
    string Name,
    string? S3BucketName = null,
    string? S3Prefix = null,
    string? S3Region = null,
    string? S3RoleArn = null,
    string? CwLogGroupName = null,
    string? CwRegion = null,
    string? CwRoleArn = null,
    string? SiemWebhookUrl = null,
    string? SiemAuthHeader = null,
    string? SiemPayloadFormat = null);

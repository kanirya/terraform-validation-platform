using System.Text;
using System.Text.Json;
using Amazon.CloudWatchLogs;
using Amazon.CloudWatchLogs.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class AuditLogExporterService : IAuditLogExporter
{
    /// <summary>
    /// Maximum number of events per export batch. Batches are dispatched when they reach this
    /// size or when the <see cref="AuditExportBackgroundService"/> flush interval (60s) elapses,
    /// whichever comes first (requirement 23.2).
    /// </summary>
    public const int MaxBatchSize = 100;

    private readonly IExportDestinationRepository _destRepo;
    private readonly IAuditExportBatchRepository _batchRepo;
    private readonly IEnumerable<IExportDestinationHandler> _handlers;
    private readonly ILogger<AuditLogExporterService> _logger;
    private readonly IManagedSecretAccessor _secrets;

    public AuditLogExporterService(IExportDestinationRepository destRepo, IAuditExportBatchRepository batchRepo, IEnumerable<IExportDestinationHandler> handlers, ILogger<AuditLogExporterService> logger, IManagedSecretAccessor? secrets = null)
    {
        _destRepo = destRepo; _batchRepo = batchRepo; _handlers = handlers; _logger = logger;
        _secrets = secrets ?? Secrets.ManagedSecretAccessor.LegacyOnly;
    }

    public async Task QueueForExportAsync(AuditEntry entry, CancellationToken ct = default)
    {
        // Events without an organization cannot be routed to org-scoped destinations.
        if (entry.OrganizationId is null) return;

        var destinations = await _destRepo.GetByOrgAsync(entry.OrganizationId.Value, ct);
        foreach (var dest in destinations.Where(d => d.IsActive))
        {
            // Accumulate the event into the current open batch for this destination, creating a
            // new batch when none exists or the current one has reached the max size. This keeps
            // every batch at or below MaxBatchSize events (requirement 23.2).
            var batch = await _batchRepo.GetOpenBatchAsync(dest.Id, MaxBatchSize, ct);
            if (batch is null)
            {
                await _batchRepo.AddAsync(new AuditExportBatch
                {
                    Id = Guid.NewGuid(), DestinationId = dest.Id, Status = "pending",
                    EventCount = 1, RetryCount = 0, CreatedAt = DateTime.UtcNow
                }, ct);
            }
            else
            {
                batch.EventCount++;
                await _batchRepo.UpdateAsync(batch, ct);
            }
        }
    }

    public Task<List<ExportDestination>> GetDestinationsAsync(Guid orgId, CancellationToken ct = default)
        => _destRepo.GetByOrgAsync(orgId, ct);

    public async Task<ExportDestination> ConfigureDestinationAsync(Guid orgId, ExportDestinationConfig config, CancellationToken ct = default)
    {
        // Reject configurations that are missing the fields required for their destination type
        // before spending a network round-trip on the connectivity probe (Requirements 22.3-22.5).
        var validationError = ValidateConfig(config);
        if (validationError is not null)
            throw new System.InvalidOperationException(validationError);

        var dest = MapToDestination(orgId, config);

        // Validate connectivity by sending a test event; reject the save (do not persist) if the
        // destination is unreachable, surfacing the specific failure detail (Requirements 22.6, 22.7).
        var result = await TestConnectivityAsync(config, ct);
        if (!result.Success)
            throw new System.InvalidOperationException(
                $"Connectivity test failed for export destination: {result.ErrorMessage ?? "destination unreachable"}");

        // Store the SIEM credential enveloped when a protector is available (Requirements 12.1,
        // 12.5). The legacy column is nullable, so it is cleared rather than persisting a second,
        // unprotected copy of the credential next to the ciphertext (Requirement 12.3).
        if (await _secrets.WriteAsync(dest, dest.SiemAuthHeader, ct))
            dest.SiemAuthHeader = null;

        return await _destRepo.AddAsync(dest, ct);
    }

    public async Task<ConnectivityResult> TestConnectivityAsync(ExportDestinationConfig config, CancellationToken ct = default)
    {
        var validationError = ValidateConfig(config);
        if (validationError is not null)
            return ConnectivityResult.Fail(validationError);

        var handler = _handlers.FirstOrDefault(h => h.DestinationType == config.DestinationType);
        if (handler is null)
            return ConnectivityResult.Fail($"Unsupported export destination type '{config.DestinationType}'.");

        // Map the full configuration (including region and cross-account role ARNs) so the probe
        // exercises the same connection settings the real deliveries will use.
        var dest = MapToDestination(Guid.Empty, config);
        return await handler.TestConnectivityAsync(dest, ct);
    }

    /// <summary>
    /// Projects a validated <see cref="ExportDestinationConfig"/> onto a persistable
    /// <see cref="ExportDestination"/> entity, carrying every destination-type-specific field
    /// (S3 bucket/prefix/region/role ARN, CloudWatch log group/region/role ARN, SIEM
    /// URL/auth header/format).
    /// </summary>
    private static ExportDestination MapToDestination(Guid orgId, ExportDestinationConfig config) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = orgId,
        DestinationType = config.DestinationType, Name = config.Name,
        S3BucketName = config.S3BucketName, S3Prefix = config.S3Prefix,
        S3Region = config.S3Region, S3RoleArn = config.S3RoleArn,
        CwLogGroupName = config.CwLogGroupName, CwRegion = config.CwRegion, CwRoleArn = config.CwRoleArn,
        SiemWebhookUrl = config.SiemWebhookUrl, SiemAuthHeader = config.SiemAuthHeader,
        SiemPayloadFormat = config.SiemPayloadFormat,
        IsActive = true, CreatedAt = DateTime.UtcNow
    };

    /// <summary>
    /// Validates that an export destination configuration supplies all fields required for its
    /// declared type. Returns a human-readable error describing the first problem found, or
    /// <c>null</c> when the configuration is complete (Requirements 22.2-22.5). Validation is
    /// case-insensitive on the destination type.
    /// </summary>
    public static string? ValidateConfig(ExportDestinationConfig config)
    {
        if (config is null) return "Export destination configuration is required.";
        if (string.IsNullOrWhiteSpace(config.Name)) return "Export destination name is required.";
        if (string.IsNullOrWhiteSpace(config.DestinationType)) return "Export destination type is required.";

        switch (config.DestinationType.Trim().ToLowerInvariant())
        {
            case "s3":
                // S3 requires bucket, prefix, region, and IAM role ARN for cross-account access (22.3).
                if (string.IsNullOrWhiteSpace(config.S3BucketName)) return "S3 bucket name is required.";
                if (string.IsNullOrWhiteSpace(config.S3Prefix)) return "S3 prefix is required.";
                if (string.IsNullOrWhiteSpace(config.S3Region)) return "S3 region is required.";
                if (string.IsNullOrWhiteSpace(config.S3RoleArn)) return "S3 IAM role ARN is required.";
                return null;

            case "cloudwatch":
                // CloudWatch requires log group, region, and IAM role ARN (22.4).
                if (string.IsNullOrWhiteSpace(config.CwLogGroupName)) return "CloudWatch log group name is required.";
                if (string.IsNullOrWhiteSpace(config.CwRegion)) return "CloudWatch region is required.";
                if (string.IsNullOrWhiteSpace(config.CwRoleArn)) return "CloudWatch IAM role ARN is required.";
                return null;

            case "siem":
                // SIEM requires webhook URL, auth header, and a supported payload format (22.5).
                if (string.IsNullOrWhiteSpace(config.SiemWebhookUrl)) return "SIEM webhook URL is required.";
                if (!Uri.TryCreate(config.SiemWebhookUrl, UriKind.Absolute, out var uri) ||
                    !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    return "SIEM webhook URL must be an absolute HTTPS URL.";
                if (string.IsNullOrWhiteSpace(config.SiemAuthHeader)) return "SIEM authentication header is required.";
                if (string.IsNullOrWhiteSpace(config.SiemPayloadFormat)) return "SIEM payload format is required.";
                if (!string.Equals(config.SiemPayloadFormat, "json", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(config.SiemPayloadFormat, "cef", StringComparison.OrdinalIgnoreCase))
                    return "SIEM payload format must be either 'json' or 'cef'.";
                return null;

            default:
                return $"Unsupported export destination type '{config.DestinationType}'. Supported types: s3, cloudwatch, siem.";
        }
    }

    public Task DeleteDestinationAsync(Guid destinationId, CancellationToken ct = default)
        => _destRepo.DeleteAsync(destinationId, ct);
}

public class S3ExportDestinationHandler : IExportDestinationHandler
{
    private readonly IAmazonS3 _s3;
    public string DestinationType => "s3";

    public S3ExportDestinationHandler(IAmazonS3 s3) => _s3 = s3;

    public async Task<ConnectivityResult> TestConnectivityAsync(ExportDestination dest, CancellationToken ct = default)
    {
        try
        {
            await _s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = dest.S3BucketName, MaxKeys = 1 }, ct);
            return ConnectivityResult.Ok();
        }
        catch (Exception ex)
        {
            return ConnectivityResult.Fail($"Unable to reach S3 bucket '{dest.S3BucketName}': {ex.Message}");
        }
    }

    public async Task DeliverBatchAsync(ExportDestination dest, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        // Audit events are written as newline-delimited JSON (one event per line) so downstream
        // consumers can stream-parse the object (requirement 23.3).
        var key = BuildObjectKey(dest.S3Prefix, batch.CreatedAt, batch.Id);
        var ndjson = string.Join("\n", entries.Select(e => JsonSerializer.Serialize(e)));

        await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = dest.S3BucketName, Key = key,
            ContentBody = ndjson, ContentType = "application/x-ndjson"
        }, ct);
    }

    /// <summary>
    /// Builds the S3 object key for an export batch following the pattern
    /// <c>{prefix}/{year}/{month}/{day}/{hour}/{batch-id}.json</c> where year/month/day/hour are
    /// derived from the batch creation timestamp (requirement 23.3). The timestamp is normalized
    /// to UTC so the partitioning is stable regardless of the source kind.
    /// </summary>
    public static string BuildObjectKey(string? prefix, DateTime batchCreatedAt, Guid batchId)
    {
        var ts = batchCreatedAt.ToUniversalTime();
        var trimmedPrefix = prefix?.Trim('/');
        var datePath = $"{ts:yyyy}/{ts:MM}/{ts:dd}/{ts:HH}/{batchId}.json";
        return string.IsNullOrEmpty(trimmedPrefix) ? datePath : $"{trimmedPrefix}/{datePath}";
    }
}

public class CloudWatchExportDestinationHandler : IExportDestinationHandler
{
    private readonly IAmazonCloudWatchLogs _logs;
    public string DestinationType => "cloudwatch";

    public CloudWatchExportDestinationHandler(IAmazonCloudWatchLogs logs) => _logs = logs;

    public async Task<ConnectivityResult> TestConnectivityAsync(ExportDestination dest, CancellationToken ct = default)
    {
        try
        {
            // Verify the configured log group is reachable and exists. DescribeLogGroups with an
            // exact-name prefix lets us confirm the target group is present without writing data.
            var resp = await _logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest
            {
                LogGroupNamePrefix = dest.CwLogGroupName,
                Limit = 50
            }, ct);

            var found = resp.LogGroups.Any(g => string.Equals(g.LogGroupName, dest.CwLogGroupName, StringComparison.Ordinal));
            return found
                ? ConnectivityResult.Ok()
                : ConnectivityResult.Fail($"CloudWatch log group '{dest.CwLogGroupName}' was not found in region '{dest.CwRegion}'.");
        }
        catch (Exception ex)
        {
            return ConnectivityResult.Fail($"Unable to reach CloudWatch log group '{dest.CwLogGroupName}': {ex.Message}");
        }
    }

    public async Task DeliverBatchAsync(ExportDestination dest, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        // Each batch is written to its own log stream so deliveries never contend for a shared
        // sequence token. Events are emitted as structured JSON payloads (one per log event) so
        // downstream CloudWatch Logs Insights queries can parse individual fields (requirement 23.4).
        var streamName = BuildLogStreamName(batch.CreatedAt, batch.Id);

        await EnsureLogStreamAsync(dest.CwLogGroupName!, streamName, ct);

        if (entries.Count == 0) return;

        var logEvents = entries
            // CloudWatch requires log events within a PutLogEvents call to be ordered by timestamp.
            .OrderBy(e => e.Timestamp)
            .Select(e => new InputLogEvent
            {
                Timestamp = e.Timestamp.ToUniversalTime(),
                Message = JsonSerializer.Serialize(e)
            })
            .ToList();

        await _logs.PutLogEventsAsync(new PutLogEventsRequest
        {
            LogGroupName = dest.CwLogGroupName,
            LogStreamName = streamName,
            LogEvents = logEvents
        }, ct);
    }

    /// <summary>
    /// Builds a deterministic log stream name for an export batch following the pattern
    /// <c>{year}/{month}/{day}/{batch-id}</c> (UTC), giving each batch an isolated, time-partitioned
    /// stream within the configured log group.
    /// </summary>
    public static string BuildLogStreamName(DateTime batchCreatedAt, Guid batchId)
    {
        var ts = batchCreatedAt.ToUniversalTime();
        return $"{ts:yyyy}/{ts:MM}/{ts:dd}/{batchId}";
    }

    private async Task EnsureLogStreamAsync(string logGroupName, string streamName, CancellationToken ct)
    {
        try
        {
            await _logs.CreateLogStreamAsync(new CreateLogStreamRequest
            {
                LogGroupName = logGroupName,
                LogStreamName = streamName
            }, ct);
        }
        catch (ResourceAlreadyExistsException)
        {
            // Stream already present (e.g. a retried delivery) — safe to reuse it.
        }
    }
}

public class SiemExportDestinationHandler : IExportDestinationHandler
{
    /// <summary>Content type used when POSTing a JSON array of events (requirement 23.5).</summary>
    public const string JsonContentType = "application/json";

    /// <summary>
    /// Content type used when POSTing CEF (Common Event Format) events. CEF is a plain-text,
    /// newline-delimited format, so it is sent as <c>text/plain</c> (requirement 22.5).
    /// </summary>
    public const string CefContentType = "text/plain";

    private readonly IHttpClientFactory _http;
    private readonly IManagedSecretAccessor _secrets;
    public string DestinationType => "siem";

    public SiemExportDestinationHandler(IHttpClientFactory http, IManagedSecretAccessor? secrets = null)
    {
        _http = http;
        _secrets = secrets ?? Secrets.ManagedSecretAccessor.LegacyOnly;
    }

    public async Task<ConnectivityResult> TestConnectivityAsync(ExportDestination dest, CancellationToken ct = default)
    {
        try
        {
            var client = _http.CreateClient();
            var authHeader = await ResolveAuthHeaderAsync(dest, ct);
            if (!string.IsNullOrEmpty(authHeader))
                client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authHeader);

            // Send an empty payload in the destination's configured format so the connectivity
            // probe exercises the same content-type the real deliveries will use.
            var (body, contentType) = BuildPayload(dest.SiemPayloadFormat, Array.Empty<AuditEntry>());
            var testPayload = new StringContent(body, Encoding.UTF8, contentType);
            var resp = await client.PostAsync(dest.SiemWebhookUrl, testPayload, ct);

            return resp.IsSuccessStatusCode
                ? ConnectivityResult.Ok()
                : ConnectivityResult.Fail(
                    $"SIEM webhook '{dest.SiemWebhookUrl}' returned HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        }
        catch (Exception ex)
        {
            return ConnectivityResult.Fail($"Unable to reach SIEM webhook '{dest.SiemWebhookUrl}': {ex.Message}");
        }
    }

    public async Task DeliverBatchAsync(ExportDestination dest, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        var client = _http.CreateClient();
        var authHeader = await ResolveAuthHeaderAsync(dest, ct);
        if (!string.IsNullOrEmpty(authHeader))
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authHeader);

        var (body, contentType) = BuildPayload(dest.SiemPayloadFormat, entries);
        var content = new StringContent(body, Encoding.UTF8, contentType);
        var resp = await client.PostAsync(dest.SiemWebhookUrl, content, ct);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Resolves the destination's SIEM authorization header. Migrated destinations have it in the
    /// envelope columns and it is recovered by unwrapping the data-encryption key (Req 12.4);
    /// destinations the migration has not reached still read it from the legacy
    /// <c>siem_auth_header</c> column (Req 14.2).
    /// </summary>
    private Task<string?> ResolveAuthHeaderAsync(ExportDestination dest, CancellationToken ct)
        => _secrets.ReadAsync(dest, dest.SiemAuthHeader, ct: ct);

    /// <summary>
    /// Serializes a batch of audit events into the requested SIEM payload format and returns the
    /// body together with the content-type header that must accompany it (requirement 23.5).
    /// When <paramref name="payloadFormat"/> is <c>"cef"</c> (case-insensitive) events are rendered
    /// as newline-delimited CEF records; otherwise events are POSTed as a JSON array. Any
    /// unrecognized or null format falls back to JSON.
    /// </summary>
    public static (string Body, string ContentType) BuildPayload(string? payloadFormat, IReadOnlyList<AuditEntry> entries)
    {
        if (string.Equals(payloadFormat, "cef", StringComparison.OrdinalIgnoreCase))
        {
            var cef = string.Join("\n", entries.Select(BuildCefMessage));
            return (cef, CefContentType);
        }

        return (JsonSerializer.Serialize(entries), JsonContentType);
    }

    /// <summary>
    /// Renders a single audit event as an ArcSight Common Event Format (CEF) record:
    /// <c>CEF:0|Vendor|Product|Version|SignatureId|Name|Severity|Extension</c>. Header fields
    /// escape backslashes and pipes; extension values escape backslashes and equals signs, as
    /// required by the CEF specification.
    /// </summary>
    public static string BuildCefMessage(AuditEntry entry)
    {
        var severity = string.Equals(entry.Outcome, "failure", StringComparison.OrdinalIgnoreCase) ? 7 : 3;

        var extension = new StringBuilder();
        AppendExtension(extension, "rt", entry.Timestamp.ToUniversalTime().ToString("o"));
        AppendExtension(extension, "suser", entry.ActorEmail ?? entry.UserId);
        AppendExtension(extension, "src", entry.IpAddress);
        AppendExtension(extension, "outcome", entry.Outcome);
        AppendExtension(extension, "cs1Label", "targetEnvironment");
        AppendExtension(extension, "cs1", entry.TargetEnvironment);
        AppendExtension(extension, "cs2Label", "resourceType");
        AppendExtension(extension, "cs2", entry.ResourceType);
        AppendExtension(extension, "cs3Label", "resourceId");
        AppendExtension(extension, "cs3", entry.ResourceId);
        AppendExtension(extension, "cs4Label", "correlationId");
        AppendExtension(extension, "cs4", entry.CorrelationId?.ToString());

        var header = string.Join("|", new[]
        {
            "CEF:0",
            "TerraformValidation",
            "AuditLog",
            "1.0",
            EscapeCefHeader(entry.Operation),
            EscapeCefHeader(entry.Operation),
            severity.ToString()
        });

        return $"{header}|{extension}".TrimEnd();
    }

    private static void AppendExtension(StringBuilder sb, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (sb.Length > 0) sb.Append(' ');
        sb.Append(key).Append('=').Append(EscapeCefExtensionValue(value));
    }

    private static string EscapeCefHeader(string value)
        => value.Replace("\\", "\\\\").Replace("|", "\\|");

    private static string EscapeCefExtensionValue(string value)
        => value.Replace("\\", "\\\\").Replace("=", "\\=").Replace("\n", "\\n").Replace("\r", string.Empty);
}

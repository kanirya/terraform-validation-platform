using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class AuditLogExporterServiceTests
{
    // ---- S3 object key format (Requirement 23.3) ----

    [Fact]
    public void BuildObjectKey_FollowsPrefixYearMonthDayHourBatchIdPattern()
    {
        var batchId = Guid.NewGuid();
        var createdAt = new DateTime(2026, 3, 7, 9, 42, 11, DateTimeKind.Utc);

        var key = S3ExportDestinationHandler.BuildObjectKey("audit/exports", createdAt, batchId);

        Assert.Equal($"audit/exports/2026/03/07/09/{batchId}.json", key);
    }

    [Fact]
    public void BuildObjectKey_DerivesDatePartsFromBatchTimestampInUtc()
    {
        var batchId = Guid.NewGuid();
        // A non-UTC timestamp must be normalized to UTC before partitioning.
        var createdAtLocal = new DateTimeOffset(2026, 1, 1, 2, 0, 0, TimeSpan.FromHours(5)).UtcDateTime;

        var key = S3ExportDestinationHandler.BuildObjectKey("p", createdAtLocal, batchId);

        // 2026-01-01T02:00:00+05:00 == 2025-12-31T21:00:00Z
        Assert.Equal($"p/2025/12/31/21/{batchId}.json", key);
    }

    [Fact]
    public void BuildObjectKey_HandlesEmptyPrefixWithoutLeadingSlash()
    {
        var batchId = Guid.NewGuid();
        var createdAt = new DateTime(2026, 12, 25, 0, 5, 0, DateTimeKind.Utc);

        Assert.Equal($"2026/12/25/00/{batchId}.json", S3ExportDestinationHandler.BuildObjectKey(null, createdAt, batchId));
        Assert.Equal($"2026/12/25/00/{batchId}.json", S3ExportDestinationHandler.BuildObjectKey("", createdAt, batchId));
    }

    [Fact]
    public void BuildObjectKey_TrimsSurroundingSlashesFromPrefix()
    {
        var batchId = Guid.NewGuid();
        var createdAt = new DateTime(2026, 6, 15, 13, 0, 0, DateTimeKind.Utc);

        var key = S3ExportDestinationHandler.BuildObjectKey("/audit/logs/", createdAt, batchId);

        Assert.Equal($"audit/logs/2026/06/15/13/{batchId}.json", key);
    }

    // ---- Queue to all configured destinations (Requirement 23.1) ----

    [Fact]
    public async Task QueueForExport_CreatesBatchForEachActiveDestination()
    {
        var orgId = Guid.NewGuid();
        var destRepo = new FakeDestRepo();
        destRepo.Items.Add(ActiveDest(orgId));
        destRepo.Items.Add(ActiveDest(orgId));
        destRepo.Items.Add(new ExportDestination { Id = Guid.NewGuid(), OrganizationId = orgId, DestinationType = "s3", IsActive = false });
        var batchRepo = new FakeBatchRepo();
        var service = NewService(destRepo, batchRepo);

        await service.QueueForExportAsync(Entry(orgId));

        // One batch per active destination; inactive destination is skipped.
        Assert.Equal(2, batchRepo.Batches.Count);
        Assert.All(batchRepo.Batches, b => Assert.Equal(1, b.EventCount));
    }

    [Fact]
    public async Task QueueForExport_IgnoresEntryWithoutOrganization()
    {
        var destRepo = new FakeDestRepo();
        var batchRepo = new FakeBatchRepo();
        var service = NewService(destRepo, batchRepo);

        await service.QueueForExportAsync(new AuditEntry { Id = Guid.NewGuid(), OrganizationId = null });

        Assert.Empty(batchRepo.Batches);
    }

    // ---- Batch accumulation up to 100 events (Requirement 23.2) ----

    [Fact]
    public async Task QueueForExport_AccumulatesEventsIntoSingleBatchUntilFull()
    {
        var orgId = Guid.NewGuid();
        var destRepo = new FakeDestRepo();
        destRepo.Items.Add(ActiveDest(orgId));
        var batchRepo = new FakeBatchRepo();
        var service = NewService(destRepo, batchRepo);

        for (var i = 0; i < AuditLogExporterService.MaxBatchSize; i++)
            await service.QueueForExportAsync(Entry(orgId));

        var batch = Assert.Single(batchRepo.Batches);
        Assert.Equal(AuditLogExporterService.MaxBatchSize, batch.EventCount);
    }

    [Fact]
    public async Task QueueForExport_StartsNewBatchOnceCurrentIsFull()
    {
        var orgId = Guid.NewGuid();
        var destRepo = new FakeDestRepo();
        destRepo.Items.Add(ActiveDest(orgId));
        var batchRepo = new FakeBatchRepo();
        var service = NewService(destRepo, batchRepo);

        // One more than a full batch => a second batch is opened.
        for (var i = 0; i < AuditLogExporterService.MaxBatchSize + 1; i++)
            await service.QueueForExportAsync(Entry(orgId));

        Assert.Equal(2, batchRepo.Batches.Count);
        Assert.All(batchRepo.Batches, b => Assert.True(b.EventCount <= AuditLogExporterService.MaxBatchSize));
        Assert.Equal(AuditLogExporterService.MaxBatchSize + 1, batchRepo.Batches.Sum(b => b.EventCount));
    }

    // ---- SIEM payload formats (Requirement 23.5 / 22.5) ----

    [Fact]
    public void SiemBuildPayload_DefaultsToJsonArrayWithJsonContentType()
    {
        var entries = new[] { Entry(Guid.NewGuid()), Entry(Guid.NewGuid()) };

        var (body, contentType) = SiemExportDestinationHandler.BuildPayload(null, entries);

        Assert.Equal(SiemExportDestinationHandler.JsonContentType, contentType);
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(2, doc.RootElement.GetArrayLength());
    }

    [Theory]
    [InlineData("json")]
    [InlineData("JSON")]
    [InlineData("unknown")]
    public void SiemBuildPayload_UsesJsonForNonCefFormats(string format)
    {
        var entries = new[] { Entry(Guid.NewGuid()) };

        var (body, contentType) = SiemExportDestinationHandler.BuildPayload(format, entries);

        Assert.Equal(SiemExportDestinationHandler.JsonContentType, contentType);
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind);
    }

    [Fact]
    public void SiemBuildPayload_RendersNewlineDelimitedCefWithTextContentType()
    {
        var entries = new[] { Entry(Guid.NewGuid()), Entry(Guid.NewGuid()) };

        var (body, contentType) = SiemExportDestinationHandler.BuildPayload("cef", entries);

        Assert.Equal(SiemExportDestinationHandler.CefContentType, contentType);
        var lines = body.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.StartsWith("CEF:0|TerraformValidation|AuditLog|1.0|", l));
    }

    [Fact]
    public void SiemBuildPayload_CefIsCaseInsensitive()
    {
        var (_, contentType) = SiemExportDestinationHandler.BuildPayload("CEF", new[] { Entry(Guid.NewGuid()) });

        Assert.Equal(SiemExportDestinationHandler.CefContentType, contentType);
    }

    [Fact]
    public void SiemBuildCefMessage_MapsFieldsAndUsesHigherSeverityForFailures()
    {
        var entry = new AuditEntry
        {
            Id = Guid.NewGuid(), Timestamp = new DateTime(2026, 3, 7, 9, 42, 11, DateTimeKind.Utc),
            UserId = "user-1", ActorEmail = "actor@example.com", IpAddress = "203.0.113.5",
            Operation = "run.applied", Outcome = "failure", ResourceType = "workspace"
        };

        var cef = SiemExportDestinationHandler.BuildCefMessage(entry);

        // Header: CEF:0|Vendor|Product|Version|SigId|Name|Severity
        var header = cef.Split('|');
        Assert.Equal("CEF:0", header[0]);
        Assert.Equal("run.applied", header[4]);
        Assert.Equal("run.applied", header[5]);
        Assert.Equal("7", header[6]); // failure => elevated severity
        Assert.Contains("suser=actor@example.com", cef);
        Assert.Contains("src=203.0.113.5", cef);
        Assert.Contains("outcome=failure", cef);
    }

    [Fact]
    public void SiemBuildCefMessage_EscapesPipeInHeaderAndEqualsInExtension()
    {
        var entry = new AuditEntry
        {
            Id = Guid.NewGuid(), Timestamp = DateTime.UtcNow, UserId = "a=b", Operation = "weird|op",
            Outcome = "success"
        };

        var cef = SiemExportDestinationHandler.BuildCefMessage(entry);

        Assert.Contains("weird\\|op", cef);   // pipe escaped in header
        Assert.Contains("suser=a\\=b", cef);  // equals escaped in extension value
    }

    // ---- Exponential backoff retry + dead-letter (Requirements 23.6, 23.7) ----

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    public void CalculateRetryDelay_IsTwoToTheRetryMinusOneSeconds(int retryNumber, int expectedSeconds)
    {
        var delay = AuditExportBackgroundService.CalculateRetryDelay(retryNumber);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    [Fact]
    public void ApplyDeliveryFailure_SchedulesBackoffAndKeepsBatchPendingUntilRetriesExhausted()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var batch = new AuditExportBatch { Id = Guid.NewGuid(), Status = "pending", RetryCount = 0 };

        // The initial attempt plus the first four retries keep the batch pending, each scheduling
        // the next attempt with an exponentially increasing backoff (1s, 2s, 4s, 8s, 16s).
        int[] expectedBackoffSeconds = { 1, 2, 4, 8, 16 };
        for (var i = 0; i < expectedBackoffSeconds.Length; i++)
        {
            var deadLettered = AuditExportBackgroundService.ApplyDeliveryFailure(batch, "boom", now);

            Assert.False(deadLettered);
            Assert.Equal("pending", batch.Status);
            Assert.Equal(i + 1, batch.RetryCount);
            Assert.Equal(now.AddSeconds(expectedBackoffSeconds[i]), batch.NextRetryAt);
        }
    }

    [Fact]
    public void ApplyDeliveryFailure_MovesBatchToDeadLetterQueueAfterFiveRetries()
    {
        var now = DateTime.UtcNow;
        var batch = new AuditExportBatch { Id = Guid.NewGuid(), Status = "pending", RetryCount = 0 };

        // Initial attempt + 5 retries = 6 failed attempts before the batch is dead-lettered.
        bool deadLettered = false;
        for (var attempt = 0; attempt < AuditExportBackgroundService.MaxRetries + 1; attempt++)
            deadLettered = AuditExportBackgroundService.ApplyDeliveryFailure(batch, "boom", now);

        Assert.True(deadLettered);
        Assert.Equal(AuditExportBackgroundService.DeadLetterStatus, batch.Status);
        Assert.Equal(AuditExportBackgroundService.MaxRetries + 1, batch.RetryCount);
        Assert.Null(batch.NextRetryAt);
        Assert.Equal("boom", batch.ErrorMessage);
    }

    [Fact]
    public void CalculateRetryDelay_ClampsNonPositiveRetryNumbersToTheFirstDelay()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), AuditExportBackgroundService.CalculateRetryDelay(0));
        Assert.Equal(TimeSpan.FromSeconds(1), AuditExportBackgroundService.CalculateRetryDelay(-3));
    }

    // ---- Destination configuration field validation (Requirements 22.2-22.5) ----

    [Fact]
    public void ValidateConfig_S3_RequiresBucketPrefixRegionAndRoleArn()
    {
        Assert.Null(AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "s3", "dest", S3BucketName: "b", S3Prefix: "audit", S3Region: "us-east-1", S3RoleArn: "arn:aws:iam::1:role/r")));

        Assert.Contains("bucket", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "s3", "dest", S3Prefix: "audit", S3Region: "us-east-1", S3RoleArn: "arn:aws:iam::1:role/r"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("prefix", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "s3", "dest", S3BucketName: "b", S3Region: "us-east-1", S3RoleArn: "arn:aws:iam::1:role/r"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("region", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "s3", "dest", S3BucketName: "b", S3Prefix: "audit", S3RoleArn: "arn:aws:iam::1:role/r"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("role", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "s3", "dest", S3BucketName: "b", S3Prefix: "audit", S3Region: "us-east-1"))!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateConfig_CloudWatch_RequiresLogGroupRegionAndRoleArn()
    {
        Assert.Null(AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "cloudwatch", "dest", CwLogGroupName: "/audit", CwRegion: "us-east-1", CwRoleArn: "arn:aws:iam::1:role/r")));

        Assert.Contains("log group", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "cloudwatch", "dest", CwRegion: "us-east-1", CwRoleArn: "arn:aws:iam::1:role/r"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("region", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "cloudwatch", "dest", CwLogGroupName: "/audit", CwRoleArn: "arn:aws:iam::1:role/r"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("role", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "cloudwatch", "dest", CwLogGroupName: "/audit", CwRegion: "us-east-1"))!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateConfig_Siem_RequiresHttpsUrlAuthHeaderAndSupportedFormat()
    {
        Assert.Null(AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "siem", "dest", SiemWebhookUrl: "https://siem.example.com/in", SiemAuthHeader: "Bearer x", SiemPayloadFormat: "json")));
        Assert.Null(AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "siem", "dest", SiemWebhookUrl: "https://siem.example.com/in", SiemAuthHeader: "Bearer x", SiemPayloadFormat: "CEF")));

        // Non-HTTPS URL is rejected.
        Assert.Contains("HTTPS", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "siem", "dest", SiemWebhookUrl: "http://siem.example.com/in", SiemAuthHeader: "Bearer x", SiemPayloadFormat: "json"))!, StringComparison.OrdinalIgnoreCase);
        // Missing auth header.
        Assert.Contains("authentication", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "siem", "dest", SiemWebhookUrl: "https://siem.example.com/in", SiemPayloadFormat: "json"))!, StringComparison.OrdinalIgnoreCase);
        // Unsupported format.
        Assert.Contains("format", AuditLogExporterService.ValidateConfig(new ExportDestinationConfig(
            "siem", "dest", SiemWebhookUrl: "https://siem.example.com/in", SiemAuthHeader: "Bearer x", SiemPayloadFormat: "xml"))!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateConfig_RejectsUnknownDestinationType()
    {
        var error = AuditLogExporterService.ValidateConfig(new ExportDestinationConfig("ftp", "dest"));
        Assert.Contains("Unsupported", error!, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Connectivity validation on save (Requirements 22.6, 22.7) ----

    [Fact]
    public async Task ConfigureDestination_PersistsWhenConnectivitySucceeds()
    {
        var orgId = Guid.NewGuid();
        var destRepo = new FakeDestRepo();
        var service = new AuditLogExporterService(destRepo, new FakeBatchRepo(),
            new[] { new FakeHandler("s3", ConnectivityResult.Ok()) }, NullLogger<AuditLogExporterService>.Instance);

        var config = new ExportDestinationConfig("s3", "dest",
            S3BucketName: "b", S3Prefix: "audit", S3Region: "us-east-1", S3RoleArn: "arn:aws:iam::1:role/r");

        var result = await service.ConfigureDestinationAsync(orgId, config);

        Assert.Single(destRepo.Items);
        Assert.Equal("arn:aws:iam::1:role/r", result.S3RoleArn); // full field mapping is preserved
    }

    [Fact]
    public async Task ConfigureDestination_RejectsAndDoesNotPersistWhenConnectivityFails()
    {
        var destRepo = new FakeDestRepo();
        var service = new AuditLogExporterService(destRepo, new FakeBatchRepo(),
            new[] { new FakeHandler("s3", ConnectivityResult.Fail("bucket unreachable")) }, NullLogger<AuditLogExporterService>.Instance);

        var config = new ExportDestinationConfig("s3", "dest",
            S3BucketName: "b", S3Prefix: "audit", S3Region: "us-east-1", S3RoleArn: "arn:aws:iam::1:role/r");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ConfigureDestinationAsync(Guid.NewGuid(), config));

        Assert.Contains("bucket unreachable", ex.Message);
        Assert.Empty(destRepo.Items); // not saved until connectivity confirmed
    }

    [Fact]
    public async Task ConfigureDestination_RejectsInvalidConfigBeforeConnectivityTest()
    {
        var destRepo = new FakeDestRepo();
        var handler = new FakeHandler("s3", ConnectivityResult.Ok());
        var service = new AuditLogExporterService(destRepo, new FakeBatchRepo(),
            new[] { handler }, NullLogger<AuditLogExporterService>.Instance);

        // Missing the required role ARN.
        var config = new ExportDestinationConfig("s3", "dest", S3BucketName: "b", S3Prefix: "audit", S3Region: "us-east-1");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ConfigureDestinationAsync(Guid.NewGuid(), config));

        Assert.Empty(destRepo.Items);
        Assert.False(handler.WasProbed); // rejected before the connectivity probe
    }

    [Fact]
    public async Task TestConnectivity_ReturnsFailureForUnsupportedType()
    {
        var service = NewService(new FakeDestRepo(), new FakeBatchRepo());

        var result = await service.TestConnectivityAsync(new ExportDestinationConfig(
            "siem", "dest", SiemWebhookUrl: "https://x.example.com", SiemAuthHeader: "Bearer x", SiemPayloadFormat: "json"));

        // No handlers registered => unsupported.
        Assert.False(result.Success);
        Assert.Contains("Unsupported", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Helpers ----

    private static AuditLogExporterService NewService(FakeDestRepo destRepo, FakeBatchRepo batchRepo)
        => new(destRepo, batchRepo, Array.Empty<IExportDestinationHandler>(), NullLogger<AuditLogExporterService>.Instance);

    private sealed class FakeHandler : IExportDestinationHandler
    {
        private readonly ConnectivityResult _result;
        public FakeHandler(string type, ConnectivityResult result) { DestinationType = type; _result = result; }
        public string DestinationType { get; }
        public bool WasProbed { get; private set; }

        public Task<ConnectivityResult> TestConnectivityAsync(ExportDestination destination, CancellationToken ct = default)
        {
            WasProbed = true;
            return Task.FromResult(_result);
        }

        public Task DeliverBatchAsync(ExportDestination destination, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private static ExportDestination ActiveDest(Guid orgId) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = orgId, DestinationType = "s3", Name = "dest", IsActive = true
    };

    private static AuditEntry Entry(Guid orgId) => new()
    {
        Id = Guid.NewGuid(), Timestamp = DateTime.UtcNow, UserId = "user-1", ActorEmail = "user@example.com",
        Operation = "run.applied", ResourceType = "workspace", ResourceId = Guid.NewGuid().ToString(),
        OrganizationId = orgId, IpAddress = "203.0.113.5", Outcome = "success"
    };

    // ---- In-memory fakes ----

    private sealed class FakeDestRepo : IExportDestinationRepository
    {
        public List<ExportDestination> Items { get; } = new();

        public Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(Items.Where(d => d.OrganizationId == orgId).ToList());

        public Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(d => d.Id == id));

        public Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default)
        {
            Items.Add(destination);
            return Task.FromResult(destination);
        }

        public Task UpdateAsync(ExportDestination destination, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Items.RemoveAll(d => d.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBatchRepo : IAuditExportBatchRepository
    {
        public List<AuditExportBatch> Batches { get; } = new();

        public Task<List<AuditExportBatch>> GetPendingAsync(CancellationToken ct = default)
            => Task.FromResult(Batches.Where(b => b.Status == "pending").ToList());

        public Task<List<AuditExportBatch>> GetFailedAsync(CancellationToken ct = default)
            => Task.FromResult(Batches.Where(b => b.Status == "failed").ToList());

        public Task<AuditExportBatch?> GetOpenBatchAsync(Guid destinationId, int maxSize, CancellationToken ct = default)
            => Task.FromResult(Batches
                .Where(b => b.DestinationId == destinationId && b.Status == "pending" && b.EventCount < maxSize)
                .OrderBy(b => b.CreatedAt)
                .FirstOrDefault());

        public Task<AuditExportBatch> AddAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            Batches.Add(batch);
            return Task.FromResult(batch);
        }

        public Task UpdateAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            // Entity is tracked by reference in the fake; nothing to persist.
            if (!Batches.Contains(batch)) Batches.Add(batch);
            return Task.CompletedTask;
        }
    }
}

using System.Net;
using Amazon.CloudWatchLogs;
using Amazon.CloudWatchLogs.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.IntegrationTests.CrossFeature;

/// <summary>
/// Cross-feature integration test for the audit export flow (Requirement 23.1):
/// event → queue → batch (≤100 events) → deliver to S3 / CloudWatch / SIEM.
///
/// Drives the real <see cref="AuditLogExporterService"/> batching logic and the real
/// S3 / CloudWatch / SIEM delivery handlers. The external S3, CloudWatch, and SIEM endpoints are
/// intercepted (in-memory) so deliveries are captured and asserted without any network calls,
/// per the design's Testing Strategy.
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Flow", "AuditExport")]
public class AuditExportFlowTests
{
    private static readonly Guid OrgId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    private static AuditEntry Event(int i) => new()
    {
        Id = Guid.NewGuid(),
        Timestamp = new DateTime(2026, 3, 4, 5, 0, 0, DateTimeKind.Utc).AddSeconds(i),
        UserId = $"user-{i}",
        ActorEmail = $"user{i}@example.com",
        Operation = "run.apply",
        ResourceType = "run",
        ResourceId = $"run-{i}",
        OrganizationId = OrgId,
        IpAddress = "203.0.113.7",
        Outcome = "success"
    };

    // ---- event → queue → batch (Property 14: batch size invariant) ----

    [Fact]
    public async Task QueueingEvents_AccumulatesIntoBatchesOfAtMost100()
    {
        var destRepo = new FakeExportDestinationRepository();
        var dest = new ExportDestination { Id = Guid.NewGuid(), OrganizationId = OrgId, DestinationType = "s3", Name = "s3", IsActive = true };
        await destRepo.AddAsync(dest);
        var batchRepo = new FakeBatchRepository();

        var exporter = new AuditLogExporterService(destRepo, batchRepo,
            Array.Empty<IExportDestinationHandler>(), NullLogger<AuditLogExporterService>.Instance);

        const int total = 250;
        for (var i = 0; i < total; i++)
            await exporter.QueueForExportAsync(Event(i));

        var batches = batchRepo.All;
        Assert.Equal(3, batches.Count); // 100 + 100 + 50
        Assert.All(batches, b => Assert.True(b.EventCount <= AuditLogExporterService.MaxBatchSize));
        Assert.Equal(total, batches.Sum(b => b.EventCount));
    }

    [Fact]
    public async Task QueueingEvent_WithoutOrganization_IsSkipped()
    {
        var destRepo = new FakeExportDestinationRepository();
        var batchRepo = new FakeBatchRepository();
        var exporter = new AuditLogExporterService(destRepo, batchRepo,
            Array.Empty<IExportDestinationHandler>(), NullLogger<AuditLogExporterService>.Instance);

        var orphan = Event(0);
        orphan.OrganizationId = null;
        await exporter.QueueForExportAsync(orphan);

        Assert.Empty(batchRepo.All);
    }

    // ---- deliver → S3 (Requirement 23.3: object key path format) ----

    [Fact]
    public async Task S3Delivery_WritesNdjson_WithTimePartitionedKey()
    {
        PutObjectRequest? captured = null;
        var s3 = InterceptProxy.Create<IAmazonS3>((method, args) =>
        {
            if (method.Name == "PutObjectAsync")
            {
                captured = (PutObjectRequest)args![0]!;
                return Task.FromResult(new PutObjectResponse());
            }
            return InterceptProxy.Default(method);
        });

        var handler = new S3ExportDestinationHandler(s3);
        var dest = new ExportDestination { Id = Guid.NewGuid(), OrganizationId = OrgId, DestinationType = "s3", S3BucketName = "audit-bucket", S3Prefix = "logs" };
        var batch = new AuditExportBatch { Id = Guid.NewGuid(), DestinationId = dest.Id, CreatedAt = new DateTime(2026, 3, 4, 5, 0, 0, DateTimeKind.Utc) };
        var entries = new[] { Event(1), Event(2) };

        await handler.DeliverBatchAsync(dest, batch, entries);

        Assert.NotNull(captured);
        Assert.Equal("audit-bucket", captured!.BucketName);
        Assert.Equal($"logs/2026/03/04/05/{batch.Id}.json", captured.Key);

        // Body is newline-delimited JSON, one line per event, carrying the required fields.
        var lines = captured.ContentBody.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("user1@example.com", captured.ContentBody);
        Assert.Contains("\"ResourceType\":\"run\"", captured.ContentBody);
    }

    [Fact]
    public void S3ObjectKey_FollowsRequiredPattern()
    {
        var batchId = Guid.NewGuid();
        var key = S3ExportDestinationHandler.BuildObjectKey("logs", new DateTime(2026, 12, 31, 23, 0, 0, DateTimeKind.Utc), batchId);
        Assert.Equal($"logs/2026/12/31/23/{batchId}.json", key);
    }

    // ---- deliver → CloudWatch ----

    [Fact]
    public async Task CloudWatchDelivery_CreatesStream_AndPutsLogEvents()
    {
        PutLogEventsRequest? captured = null;
        var logs = InterceptProxy.Create<IAmazonCloudWatchLogs>((method, args) =>
        {
            switch (method.Name)
            {
                case "CreateLogStreamAsync":
                    return Task.FromResult(new CreateLogStreamResponse());
                case "PutLogEventsAsync":
                    captured = (PutLogEventsRequest)args![0]!;
                    return Task.FromResult(new PutLogEventsResponse());
                default:
                    return InterceptProxy.Default(method);
            }
        });

        var handler = new CloudWatchExportDestinationHandler(logs);
        var dest = new ExportDestination { Id = Guid.NewGuid(), OrganizationId = OrgId, DestinationType = "cloudwatch", CwLogGroupName = "/audit/logs", CwRegion = "us-east-1" };
        var batch = new AuditExportBatch { Id = Guid.NewGuid(), DestinationId = dest.Id, CreatedAt = new DateTime(2026, 3, 4, 5, 0, 0, DateTimeKind.Utc) };
        var entries = new[] { Event(1), Event(2), Event(3) };

        await handler.DeliverBatchAsync(dest, batch, entries);

        Assert.NotNull(captured);
        Assert.Equal("/audit/logs", captured!.LogGroupName);
        Assert.Equal(3, captured.LogEvents.Count);
    }

    // ---- deliver → SIEM ----

    [Fact]
    public async Task SiemDelivery_PostsJsonPayload_WithAuthHeader()
    {
        var factory = new FakeHttpClientFactory();
        var handler = new SiemExportDestinationHandler(factory);
        var dest = new ExportDestination
        {
            Id = Guid.NewGuid(), OrganizationId = OrgId, DestinationType = "siem",
            SiemWebhookUrl = "https://siem.example.com/ingest", SiemAuthHeader = "Bearer token-abc", SiemPayloadFormat = "json"
        };
        var batch = new AuditExportBatch { Id = Guid.NewGuid(), DestinationId = dest.Id, CreatedAt = DateTime.UtcNow };
        var entries = new[] { Event(1) };

        await handler.DeliverBatchAsync(dest, batch, entries);

        var req = factory.Capturing.Request;
        Assert.NotNull(req);
        Assert.Equal(HttpMethod.Post, req!.Method);
        Assert.Equal("https://siem.example.com/ingest", req.RequestUri!.ToString());
        Assert.Equal("Bearer token-abc", req.Headers.GetValues("Authorization").Single());
        Assert.Equal("application/json", factory.Capturing.ContentType);
        Assert.Contains("user1@example.com", factory.Capturing.Body);
    }

    [Fact]
    public async Task SiemDelivery_CefFormat_PostsTextPayload()
    {
        var factory = new FakeHttpClientFactory();
        var handler = new SiemExportDestinationHandler(factory);
        var dest = new ExportDestination
        {
            Id = Guid.NewGuid(), OrganizationId = OrgId, DestinationType = "siem",
            SiemWebhookUrl = "https://siem.example.com/ingest", SiemAuthHeader = "Bearer t", SiemPayloadFormat = "cef"
        };
        var batch = new AuditExportBatch { Id = Guid.NewGuid(), DestinationId = dest.Id, CreatedAt = DateTime.UtcNow };

        await handler.DeliverBatchAsync(dest, batch, new[] { Event(1) });

        Assert.Equal("text/plain", factory.Capturing.ContentType);
        Assert.Contains("CEF:0", factory.Capturing.Body);
    }

    // ---- fakes ----

    private sealed class FakeExportDestinationRepository : IExportDestinationRepository
    {
        private readonly List<ExportDestination> _items = new();

        public Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(_items.Where(d => d.OrganizationId == orgId).ToList());

        public Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(d => d.Id == id));

        public Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default)
        {
            _items.Add(destination);
            return Task.FromResult(destination);
        }

        public Task UpdateAsync(ExportDestination destination, CancellationToken ct = default)
        {
            var idx = _items.FindIndex(d => d.Id == destination.Id);
            if (idx >= 0) _items[idx] = destination;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _items.RemoveAll(d => d.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBatchRepository : IAuditExportBatchRepository
    {
        public List<AuditExportBatch> All { get; } = new();

        public Task<List<AuditExportBatch>> GetPendingAsync(CancellationToken ct = default)
            => Task.FromResult(All.Where(b => b.Status == "pending").ToList());

        public Task<List<AuditExportBatch>> GetFailedAsync(CancellationToken ct = default)
            => Task.FromResult(All.Where(b => b.Status == "failed").ToList());

        public Task<AuditExportBatch?> GetOpenBatchAsync(Guid destinationId, int maxSize, CancellationToken ct = default)
            => Task.FromResult(All.FirstOrDefault(b => b.DestinationId == destinationId && b.Status == "pending" && b.EventCount < maxSize));

        public Task<AuditExportBatch> AddAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            All.Add(batch);
            return Task.FromResult(batch);
        }

        public Task UpdateAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            var idx = All.FindIndex(b => b.Id == batch.Id);
            if (idx >= 0) All[idx] = batch;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        public CapturingHandler Capturing { get; } = new();
        public HttpClient CreateClient(string name) => new(Capturing);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string Body { get; private set; } = string.Empty;
        public string? ContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            if (request.Content is not null)
            {
                Body = await request.Content.ReadAsStringAsync(cancellationToken);
                ContentType = request.Content.Headers.ContentType?.MediaType;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}

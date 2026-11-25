using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.IntegrationTests;

/// <summary>
/// Tests for <see cref="AuditLogController"/> (Audit Log API).
/// Requirements: 26.1 (paginated list + filters), 26.2 (single entry with full payload),
/// 26.3 (CSV export), 26.4 (list destinations), 26.5 (create destination),
/// 26.6 (delete destination), 26.7 (401 unauthenticated), 26.8 (403 non-admin).
/// </summary>
public class AuditLogControllerTests
{
    private static readonly Guid OrgId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherOrgId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static AuditLogController BuildController(
        FakeAuditRepository audit,
        FakeAuditLogExporter? exporter = null,
        bool withOrg = true)
    {
        var httpContext = new DefaultHttpContext();
        if (withOrg) httpContext.Items["OrgId"] = OrgId.ToString();

        return new AuditLogController(exporter ?? new FakeAuditLogExporter(), audit)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static AuditEntry Entry(
        Guid? org = null,
        string userId = "user-1",
        string? actorEmail = "user1@example.com",
        string operation = "workspace.create",
        string? resourceType = "workspace",
        DateTime? timestamp = null)
        => new()
        {
            Id = Guid.NewGuid(),
            OrganizationId = org ?? OrgId,
            UserId = userId,
            ActorEmail = actorEmail,
            Operation = operation,
            ResourceType = resourceType,
            ResourceId = "res-1",
            Outcome = "success",
            Timestamp = timestamp ?? DateTime.UtcNow,
            Details = new Dictionary<string, object> { ["key"] = "value" }
        };

    // ---- 26.1: list with pagination and filters ----

    [Fact]
    public async Task GetLogs_ReturnsOrgScopedEntries()
    {
        var audit = new FakeAuditRepository(new List<AuditEntry>
        {
            Entry(org: OrgId),
            Entry(org: OtherOrgId) // must not leak across orgs
        });
        var controller = BuildController(audit);

        var result = await controller.GetLogs(null, null, null, null, null);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, GetProp<int>(ok.Value!, "total"));
    }

    [Fact]
    public async Task GetLogs_FiltersByActorActionAndResourceType()
    {
        var target = Entry(userId: "alice", actorEmail: "alice@example.com", operation: "run.apply", resourceType: "run");
        var audit = new FakeAuditRepository(new List<AuditEntry>
        {
            target,
            Entry(userId: "bob", actorEmail: "bob@example.com", operation: "workspace.create", resourceType: "workspace")
        });
        var controller = BuildController(audit);

        var byEmail = await controller.GetLogs("alice@example.com", null, null, null, null);
        Assert.Equal(1, GetProp<int>(((OkObjectResult)byEmail).Value!, "total"));

        var byResource = await controller.GetLogs(null, null, "run", null, null);
        Assert.Equal(1, GetProp<int>(((OkObjectResult)byResource).Value!, "total"));

        // action filter is passed through to the repository query
        var byAction = await controller.GetLogs(null, "run.apply", null, null, null);
        Assert.IsType<OkObjectResult>(byAction);
        Assert.Equal("run.apply", audit.LastFilters!.Operation);
    }

    [Fact]
    public async Task GetLogs_AppliesPagination()
    {
        var entries = Enumerable.Range(0, 5)
            .Select(i => Entry(timestamp: DateTime.UtcNow.AddMinutes(-i)))
            .ToList();
        var audit = new FakeAuditRepository(entries);
        var controller = BuildController(audit);

        var result = await controller.GetLogs(null, null, null, null, null, page: 2, pageSize: 2);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(5, GetProp<int>(ok.Value!, "total"));
        Assert.Equal(2, GetProp<int>(ok.Value!, "page"));
        var items = (System.Collections.IEnumerable)GetProp<object>(ok.Value!, "items");
        Assert.Equal(2, items.Cast<object>().Count());
    }

    [Fact]
    public async Task GetLogs_PassesDateRangeToRepository()
    {
        var audit = new FakeAuditRepository(new List<AuditEntry>());
        var controller = BuildController(audit);
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        await controller.GetLogs(null, null, null, from, to);

        Assert.NotNull(audit.LastFilters!.DateRange);
        Assert.Equal(from, audit.LastFilters.DateRange!.From);
        Assert.Equal(to, audit.LastFilters.DateRange.To);
    }

    [Fact]
    public async Task GetLogs_MissingOrgContext_ReturnsBadRequest()
    {
        var controller = BuildController(new FakeAuditRepository(new List<AuditEntry>()), withOrg: false);

        var result = await controller.GetLogs(null, null, null, null, null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- 26.2: single entry with full payload ----

    [Fact]
    public async Task GetLog_ReturnsEntryWithDetails()
    {
        var entry = Entry();
        var audit = new FakeAuditRepository(new List<AuditEntry> { entry });
        var controller = BuildController(audit);

        var result = await controller.GetLog(entry.Id, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(entry.Id, GetProp<Guid>(ok.Value!, "Id"));
        Assert.NotNull(GetProp<object>(ok.Value!, "Details"));
    }

    [Fact]
    public async Task GetLog_UnknownId_ReturnsNotFound()
    {
        var audit = new FakeAuditRepository(new List<AuditEntry>());
        var controller = BuildController(audit);

        var result = await controller.GetLog(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetLog_EntryFromAnotherOrg_ReturnsNotFound()
    {
        var entry = Entry(org: OtherOrgId);
        var audit = new FakeAuditRepository(new List<AuditEntry> { entry });
        var controller = BuildController(audit);

        var result = await controller.GetLog(entry.Id, default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- 26.3: CSV export ----

    [Fact]
    public async Task ExportLogs_ReturnsCsvFile()
    {
        var audit = new FakeAuditRepository(new List<AuditEntry> { Entry(operation: "run.apply") });
        var controller = BuildController(audit);

        var result = await controller.ExportLogs(null, null, null, null, null);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("text/csv", file.ContentType);
        var csv = System.Text.Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("Id,Timestamp,Actor", csv);
        Assert.Contains("run.apply", csv);
    }

    [Fact]
    public async Task ExportLogs_EscapesFieldsContainingCommas()
    {
        var audit = new FakeAuditRepository(new List<AuditEntry>
        {
            Entry(operation: "resource,with,commas")
        });
        var controller = BuildController(audit);

        var result = await controller.ExportLogs(null, null, null, null, null);

        var file = Assert.IsType<FileContentResult>(result);
        var csv = System.Text.Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("\"resource,with,commas\"", csv);
    }

    // ---- 26.4 / 26.5 / 26.6: export destinations ----

    [Fact]
    public async Task GetDestinations_ReturnsDestinationsForOrg()
    {
        var exporter = new FakeAuditLogExporter
        {
            Destinations = new List<ExportDestination> { new() { Id = Guid.NewGuid(), OrganizationId = OrgId, Name = "s3" } }
        };
        var controller = BuildController(new FakeAuditRepository(new List<AuditEntry>()), exporter);

        var result = await controller.GetDestinations(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(OrgId, exporter.LastGetOrgId);
        Assert.Single((List<ExportDestination>)ok.Value!);
    }

    [Fact]
    public async Task ConfigureDestination_CreatesDestination()
    {
        var created = new ExportDestination { Id = Guid.NewGuid(), OrganizationId = OrgId, Name = "s3-dest" };
        var exporter = new FakeAuditLogExporter { ConfigureResult = created };
        var controller = BuildController(new FakeAuditRepository(new List<AuditEntry>()), exporter);
        var config = new ExportDestinationConfig("s3", "s3-dest", S3BucketName: "b");

        var result = await controller.ConfigureDestination(config, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(created, ok.Value);
        Assert.Equal(OrgId, exporter.LastConfigureOrgId);
    }

    [Fact]
    public async Task ConfigureDestination_InvalidConfig_ReturnsBadRequest()
    {
        var exporter = new FakeAuditLogExporter { ConfigureException = new InvalidOperationException("bucket unreachable") };
        var controller = BuildController(new FakeAuditRepository(new List<AuditEntry>()), exporter);

        var result = await controller.ConfigureDestination(new ExportDestinationConfig("s3", "d"), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task DeleteDestination_RemovesDestination()
    {
        var exporter = new FakeAuditLogExporter();
        var id = Guid.NewGuid();
        var controller = BuildController(new FakeAuditRepository(new List<AuditEntry>()), exporter);

        var result = await controller.DeleteDestination(id, default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(id, exporter.LastDeletedId);
    }

    [Fact]
    public async Task DeleteDestination_UnknownId_ReturnsNotFound()
    {
        var exporter = new FakeAuditLogExporter { DeleteException = new KeyNotFoundException("missing") };
        var controller = BuildController(new FakeAuditRepository(new List<AuditEntry>()), exporter);

        var result = await controller.DeleteDestination(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- 26.7 / 26.8: authorization policy enforcement ----

    [Fact]
    public void Controller_RequiresAdminOnlyPolicy_ForAllEndpoints()
    {
        // 26.7 (401 unauthenticated) and 26.8 (403 non-admin) are enforced by the class-level
        // [Authorize(Policy = "AdminOnly")] which covers every endpoint on the controller.
        var authorize = typeof(AuditLogController).GetCustomAttribute<AuthorizeAttribute>(inherit: true);

        Assert.NotNull(authorize);
        Assert.Equal("AdminOnly", authorize!.Policy);
    }

    // ---- helpers ----

    private static T GetProp<T>(object obj, string name)
    {
        var prop = obj.GetType().GetProperty(name);
        Assert.NotNull(prop);
        return (T)prop!.GetValue(obj)!;
    }

    private sealed class FakeAuditRepository : IAuditRepository
    {
        private readonly List<AuditEntry> _entries;
        public AuditFilters? LastFilters { get; private set; }

        public FakeAuditRepository(List<AuditEntry> entries) => _entries = entries;

        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default)
        {
            LastFilters = filters;
            IEnumerable<AuditEntry> q = _entries;

            if (filters.UserId is not null)
                q = q.Where(e => e.UserId == filters.UserId);
            if (filters.Operation is not null)
                q = q.Where(e => e.Operation == filters.Operation);
            if (filters.DateRange is not null)
                q = q.Where(e => e.Timestamp >= filters.DateRange.From && e.Timestamp <= filters.DateRange.To);

            return Task.FromResult(q.OrderByDescending(e => e.Timestamp).ToList());
        }

        public Task<AuditEntry?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_entries.FirstOrDefault(e => e.Id == id));

        public Task AddAsync(AuditEntry entry, CancellationToken ct = default)
        {
            _entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<List<AuditEntry>> GetRecentAsync(int count, CancellationToken ct = default) =>
            Task.FromResult(_entries.OrderByDescending(e => e.Timestamp).Take(count).ToList());

        public Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<List<Guid?>> GetDistinctOrganizationIdsAsync(CancellationToken ct = default) =>
            Task.FromResult(_entries.Select(e => e.OrganizationId).Distinct().ToList());

        public Task<int> DeleteOlderThanForOrgAsync(Guid? organizationId, DateTime cutoff, CancellationToken ct = default) =>
            Task.FromResult(0);
    }

    private sealed class FakeAuditLogExporter : IAuditLogExporter
    {
        public List<ExportDestination> Destinations { get; set; } = new();
        public ExportDestination ConfigureResult { get; set; } = new();
        public InvalidOperationException? ConfigureException { get; set; }
        public Exception? DeleteException { get; set; }

        public Guid LastGetOrgId { get; private set; }
        public Guid LastConfigureOrgId { get; private set; }
        public Guid LastDeletedId { get; private set; }

        public Task QueueForExportAsync(AuditEntry entry, CancellationToken ct = default) => Task.CompletedTask;

        public Task<List<ExportDestination>> GetDestinationsAsync(Guid orgId, CancellationToken ct = default)
        {
            LastGetOrgId = orgId;
            return Task.FromResult(Destinations);
        }

        public Task<ExportDestination> ConfigureDestinationAsync(Guid orgId, ExportDestinationConfig config, CancellationToken ct = default)
        {
            LastConfigureOrgId = orgId;
            if (ConfigureException is not null) throw ConfigureException;
            return Task.FromResult(ConfigureResult);
        }

        public Task<ConnectivityResult> TestConnectivityAsync(ExportDestinationConfig config, CancellationToken ct = default) =>
            Task.FromResult(ConnectivityResult.Ok());

        public Task DeleteDestinationAsync(Guid destinationId, CancellationToken ct = default)
        {
            LastDeletedId = destinationId;
            if (DeleteException is not null) throw DeleteException;
            return Task.CompletedTask;
        }
    }
}

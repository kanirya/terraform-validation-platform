using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class EnvironmentCleanupServiceTests
{
    // ---- Allowed cleanup periods (Requirement 7.5) ----

    [Theory]
    [InlineData(7, true)]
    [InlineData(14, true)]
    [InlineData(30, true)]
    [InlineData(60, true)]
    [InlineData(90, true)]
    [InlineData(1, false)]
    [InlineData(45, false)]
    [InlineData(0, false)]
    public void IsAllowedCleanupPeriod_MatchesConfigurableValues(int days, bool expected)
    {
        var (service, _) = CreateService();
        Assert.Equal(expected, service.IsAllowedCleanupPeriod(days));
    }

    [Fact]
    public void AllowedCleanupPeriods_AreTheDocumentedSet()
    {
        var (service, _) = CreateService();
        Assert.Equal(new[] { 7, 14, 30, 60, 90 }, service.AllowedCleanupPeriods);
    }

    // ---- Archival (Requirement 7.3) ----

    [Fact]
    public async Task RunCleanup_ArchivesDevWorkspaceIdleBeyondDefaultPeriod()
    {
        var (service, ctx) = CreateService();
        var ws = DevWorkspace(createdDaysAgo: 40); // no runs, 40 days old > 30 default
        ctx.Workspaces.Items.Add(ws);

        var result = await service.RunCleanupAsync();

        Assert.Equal(1, result.Archived);
        Assert.True(ws.IsArchived);
        Assert.NotNull(ws.ArchivedAt);
        Assert.Contains(ctx.Notifications.Events, e => e.EventType == "workspace.archived");
    }

    [Fact]
    public async Task RunCleanup_UsesLatestRunDateForIdleness()
    {
        var (service, ctx) = CreateService();
        var ws = DevWorkspace(createdDaysAgo: 100);
        ctx.Workspaces.Items.Add(ws);
        // Recent run keeps it active despite old creation date.
        ctx.Runs.Added.Add(RunFor(ws.Id, createdDaysAgo: 2));

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.Archived);
        Assert.False(ws.IsArchived);
    }

    [Fact]
    public async Task RunCleanup_DoesNotArchiveStagingOrProduction()
    {
        var (service, ctx) = CreateService();
        var staging = DevWorkspace(createdDaysAgo: 400);
        staging.EnvironmentTier = "staging";
        var prod = DevWorkspace(createdDaysAgo: 400);
        prod.EnvironmentTier = "production";
        ctx.Workspaces.Items.AddRange(new[] { staging, prod });

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.Archived);
        Assert.Equal(0, result.WorkspacesEvaluated);
        Assert.False(staging.IsArchived);
        Assert.False(prod.IsArchived);
    }

    [Fact]
    public async Task RunCleanup_SkipsAlreadyArchivedWorkspaces()
    {
        var (service, ctx) = CreateService();
        var ws = DevWorkspace(createdDaysAgo: 400);
        ws.IsArchived = true;
        ctx.Workspaces.Items.Add(ws);

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.WorkspacesEvaluated);
        Assert.Empty(ctx.Notifications.Events);
    }

    // ---- Pending-archival warning (Requirement 7.4) ----

    [Fact]
    public async Task RunCleanup_WarnsSevenDaysBeforeArchival()
    {
        var (service, ctx) = CreateService();
        // 25 days idle with 30-day period -> inside the 7-day (>=23) warning window, not yet archived.
        var ws = DevWorkspace(createdDaysAgo: 25);
        ctx.Workspaces.Items.Add(ws);

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.Archived);
        Assert.Equal(1, result.NotificationsSent);
        Assert.False(ws.IsArchived);
        Assert.NotNull(ws.ArchivalNotifiedAt);
        Assert.Contains(ctx.Notifications.Events, e => e.EventType == "workspace.archival_pending");
    }

    [Fact]
    public async Task RunCleanup_DoesNotWarnBeforeWindow()
    {
        var (service, ctx) = CreateService();
        var ws = DevWorkspace(createdDaysAgo: 10); // well before the 23-day warning threshold
        ctx.Workspaces.Items.Add(ws);

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.NotificationsSent);
        Assert.Null(ws.ArchivalNotifiedAt);
        Assert.Empty(ctx.Notifications.Events);
    }

    [Fact]
    public async Task RunCleanup_DoesNotResendWarningOnceNotified()
    {
        var (service, ctx) = CreateService();
        var ws = DevWorkspace(createdDaysAgo: 25);
        ws.ArchivalNotifiedAt = DateTime.UtcNow.AddDays(-1);
        ctx.Workspaces.Items.Add(ws);

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.NotificationsSent);
        Assert.Empty(ctx.Notifications.Events);
    }

    [Fact]
    public async Task RunCleanup_ResetsWarningWhenActivityResumes()
    {
        var (service, ctx) = CreateService();
        var ws = DevWorkspace(createdDaysAgo: 100);
        ws.ArchivalNotifiedAt = DateTime.UtcNow.AddDays(-5); // previously warned
        ctx.Workspaces.Items.Add(ws);
        ctx.Runs.Added.Add(RunFor(ws.Id, createdDaysAgo: 1)); // fresh activity

        var result = await service.RunCleanupAsync();

        Assert.Equal(0, result.Archived);
        Assert.Null(ws.ArchivalNotifiedAt);
    }

    // ---- Configurable period (Requirement 7.5) ----

    [Fact]
    public async Task RunCleanup_HonorsOrgConfiguredPeriod()
    {
        var orgId = Guid.NewGuid();
        var (service, ctx) = CreateService();
        ctx.Config.Config = new EnvironmentConfig { OrganizationId = orgId, DevAutoCleanupDays = 7 };

        var ws = DevWorkspace(createdDaysAgo: 8);
        ws.OrganizationId = orgId;
        ctx.Workspaces.Items.Add(ws);

        var result = await service.RunCleanupAsync();

        // 8 days idle exceeds the 7-day configured period -> archived.
        Assert.Equal(1, result.Archived);
        Assert.True(ws.IsArchived);
    }

    // ---- Helpers ----

    private static (EnvironmentCleanupService service, TestContext ctx) CreateService()
    {
        var ctx = new TestContext();
        var service = new EnvironmentCleanupService(
            ctx.Workspaces, ctx.Runs, ctx.Config, ctx.Notifications,
            NullLogger<EnvironmentCleanupService>.Instance);
        return (service, ctx);
    }

    private static WorkspaceEntity DevWorkspace(int createdDaysAgo) => new()
    {
        Id = Guid.NewGuid(),
        Name = "ws-" + Guid.NewGuid(),
        EnvironmentTier = "development",
        CreatedAt = DateTime.UtcNow.AddDays(-createdDaysAgo)
    };

    private static Run RunFor(Guid workspaceId, int createdDaysAgo) => new()
    {
        Id = Guid.NewGuid(),
        WorkspaceId = workspaceId,
        Environment = EnvironmentName.Dev,
        InitiatedBy = "tester",
        CreatedAt = DateTime.UtcNow.AddDays(-createdDaysAgo)
    };

    private sealed class TestContext
    {
        public FakeWorkspaceRepo Workspaces { get; } = new();
        public FakeRunRepo Runs { get; } = new();
        public FakeConfigRepo Config { get; } = new();
        public FakeNotificationService Notifications { get; } = new();
    }

    private sealed class FakeConfigRepo : IEnvironmentConfigRepository
    {
        public EnvironmentConfig? Config { get; set; }

        public Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(Config?.OrganizationId == orgId ? Config : null);

        public Task<EnvironmentConfig> UpsertAsync(EnvironmentConfig config, CancellationToken ct = default)
        {
            Config = config;
            return Task.FromResult(config);
        }
    }

    private sealed class FakeWorkspaceRepo : IWorkspaceRepository
    {
        public List<WorkspaceEntity> Items { get; } = new();
        public int UpdateCount { get; private set; }

        public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            Items.Add(workspace);
            return Task.FromResult(workspace);
        }

        public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(w => w.Id == id));

        public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
        {
            var query = environmentFilter is null
                ? Items
                : Items.Where(w => w.EnvironmentTier == environmentFilter).ToList();
            return Task.FromResult(query.ToList());
        }

        public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            UpdateCount++;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Items.RemoveAll(w => w.Id == id);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
            => Task.FromResult(Items.Any(w => w.Name == name));
    }

    private sealed class FakeRunRepo : IRunRepository
    {
        public List<Run> Added { get; } = new();

        public Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Added.First(r => r.Id == id));

        public Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(r => r.Id == id));

        public Task<List<Run>> ListAsync(TerraformValidation.Domain.Models.RunFilters filters, CancellationToken ct = default)
            => Task.FromResult(Added.ToList());

        public Task<Run?> GetLatestByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
            => Task.FromResult(Added.Where(r => r.WorkspaceId == workspaceId)
                .OrderByDescending(r => r.CreatedAt).FirstOrDefault());

        public Task<Run> AddAsync(Run run, CancellationToken ct = default)
        {
            Added.Add(run);
            return Task.FromResult(run);
        }

        public Task UpdateAsync(Run run, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FakeNotificationService : INotificationService
    {
        public List<NotificationEvent> Events { get; } = new();

        public Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default)
        {
            Events.Add(evt);
            return Task.CompletedTask;
        }

        public Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, bool unreadOnly = false, CancellationToken ct = default)
            => Task.FromResult(new List<Notification>());

        public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult(0);

        public Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

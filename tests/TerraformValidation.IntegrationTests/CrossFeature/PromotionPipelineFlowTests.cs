using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.IntegrationTests.CrossFeature;

/// <summary>
/// Cross-feature integration test for the promotion pipeline flow (Requirement 8.1):
/// dev apply → promote → staging approval gate → apply.
///
/// Drives the real <see cref="PromotionPipelineService"/> together with the real
/// <see cref="EnvironmentService"/> (approval policy + auto-approve rules), backed by
/// deterministic in-memory repositories and a recording notification service. No database,
/// network, or external dependency is involved.
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Flow", "PromotionPipeline")]
public class PromotionPipelineFlowTests
{
    private static readonly Guid OrgId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Initiator = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Approver = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");

    private sealed class Harness
    {
        public FakePromotionRepository Promotions { get; } = new();
        public FakeRunRepository Runs { get; } = new();
        public FakeWorkspaceRepository Workspaces { get; } = new();
        public FakeEnvironmentConfigRepository Configs { get; } = new();
        public RecordingNotificationService Notifications { get; } = new();
        public PromotionPipelineService Service { get; }

        public Harness()
        {
            var environmentService = new EnvironmentService(Configs, Workspaces);
            Service = new PromotionPipelineService(Promotions, Runs, Workspaces, environmentService, Notifications);
        }
    }

    private static Run AppliedDevRun(Guid workspaceId) => new()
    {
        Id = Guid.NewGuid(),
        WorkspaceId = workspaceId,
        CorrelationId = Guid.NewGuid(),
        Environment = EnvironmentName.Dev,
        Status = RunStatus.Success,
        CurrentStage = PipelineStage.Complete,
        ExecutionMode = ExecutionMode.LocalApply,
        TerraformVersion = "1.9.0",
        ProviderVersions = new Dictionary<string, string> { ["aws"] = "5.60.0" },
        SourceRef = new SourceReference("git@example.com:acme/infra.git", "abc123"),
        InitiatedBy = Initiator.ToString(),
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
        ApplyStatus = "success"
    };

    private static WorkspaceEntity Workspace(string tier) => new()
    {
        Id = Guid.NewGuid(),
        OrganizationId = OrgId,
        Name = $"ws-{tier}",
        TerraformDirectoryPath = "/tf",
        TfvarsFilePath = "/tf/terraform.tfvars",
        EnvironmentName = tier,
        EnvironmentTier = tier,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    [Fact]
    public async Task DevApply_PromoteToStaging_RequiresApproval_ThenTransitionsToApply()
    {
        var h = new Harness();
        var devWorkspace = Workspace("development");
        var stagingWorkspace = Workspace("staging");
        await h.Workspaces.AddAsync(devWorkspace);
        await h.Workspaces.AddAsync(stagingWorkspace);

        var sourceRun = AppliedDevRun(devWorkspace.Id);
        await h.Runs.AddAsync(sourceRun);

        // 1. Initiate the promotion from the applied dev run into the staging workspace.
        var promotion = await h.Service.InitiatePromotionAsync(sourceRun.Id, stagingWorkspace.Id, Initiator);

        // Staging requires approval, so the promotion parks in "pending" and a target run is created.
        Assert.Equal("pending", promotion.Status);
        Assert.NotNull(promotion.TargetRunId);
        Assert.Equal(sourceRun.Id, promotion.SourceRunId); // 8.7 traceability
        Assert.Equal("staging", promotion.TargetEnvironment);

        // Reviewers are notified of the pending approval (8.8).
        Assert.Contains(h.Notifications.Events, e => e.EventType == "promotion.approval_requested");

        // The target run must not yet be applying while approval is outstanding.
        var targetRunBefore = await h.Runs.FindByIdAsync(promotion.TargetRunId!.Value);
        Assert.Equal(ExecutionMode.PlanOnly, targetRunBefore!.ExecutionMode);

        // 2. A reviewer approves — staging needs exactly 1 approver by default.
        var approved = await h.Service.ApproveAsync(promotion.Id, Approver);

        Assert.Equal("approved", approved.Status);

        // 3. The target run transitions into the apply phase using the same configuration.
        var targetRunAfter = await h.Runs.FindByIdAsync(promotion.TargetRunId.Value);
        Assert.Equal(ExecutionMode.LocalApply, targetRunAfter!.ExecutionMode);
        Assert.Equal("pending", targetRunAfter.ApplyStatus);
        Assert.Equal(sourceRun.SourceRef, targetRunAfter.SourceRef); // same config version promoted
    }

    [Fact]
    public async Task DevApply_PromoteToDev_AutoApproves_NoApprovalGate()
    {
        var h = new Harness();
        var devWorkspace = Workspace("development");
        var devTarget = Workspace("development");
        await h.Workspaces.AddAsync(devWorkspace);
        await h.Workspaces.AddAsync(devTarget);

        var sourceRun = AppliedDevRun(devWorkspace.Id);
        await h.Runs.AddAsync(sourceRun);

        var promotion = await h.Service.InitiatePromotionAsync(sourceRun.Id, devTarget.Id, Initiator);

        // Development targets auto-approve (7.6): the promotion is immediately approved and applies.
        Assert.Equal("approved", promotion.Status);
        var targetRun = await h.Runs.FindByIdAsync(promotion.TargetRunId!.Value);
        Assert.Equal(ExecutionMode.LocalApply, targetRun!.ExecutionMode);
        Assert.DoesNotContain(h.Notifications.Events, e => e.EventType == "promotion.approval_requested");
    }

    [Fact]
    public async Task PromoteToStaging_Rejected_MarksRejected_AndNotifiesInitiator()
    {
        var h = new Harness();
        var devWorkspace = Workspace("development");
        var stagingWorkspace = Workspace("staging");
        await h.Workspaces.AddAsync(devWorkspace);
        await h.Workspaces.AddAsync(stagingWorkspace);

        var sourceRun = AppliedDevRun(devWorkspace.Id);
        await h.Runs.AddAsync(sourceRun);

        var promotion = await h.Service.InitiatePromotionAsync(sourceRun.Id, stagingWorkspace.Id, Initiator);
        var rejected = await h.Service.RejectAsync(promotion.Id, Approver, "config drift detected");

        Assert.Equal("rejected", rejected.Status);
        Assert.Contains(h.Notifications.Events, e => e.EventType == "promotion.rejected");

        // A rejected promotion cannot subsequently be approved.
        await Assert.ThrowsAnyAsync<Exception>(() => h.Service.ApproveAsync(promotion.Id, Initiator));
    }

    [Fact]
    public async Task PromoteFromNonAppliedRun_IsRejected()
    {
        var h = new Harness();
        var devWorkspace = Workspace("development");
        var stagingWorkspace = Workspace("staging");
        await h.Workspaces.AddAsync(devWorkspace);
        await h.Workspaces.AddAsync(stagingWorkspace);

        var planOnly = AppliedDevRun(devWorkspace.Id);
        planOnly.ApplyStatus = "pending"; // never applied — cannot be promoted (8.1)
        await h.Runs.AddAsync(planOnly);

        await Assert.ThrowsAnyAsync<Exception>(
            () => h.Service.InitiatePromotionAsync(planOnly.Id, stagingWorkspace.Id, Initiator));
    }

    // ---- in-memory fakes ----

    private sealed class FakePromotionRepository : IPromotionRepository
    {
        private readonly List<Promotion> _items = new();

        public Task<Promotion?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(p => p.Id == id));

        public Task<List<Promotion>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
            => Task.FromResult(_items.Where(p => p.SourceWorkspaceId == workspaceId || p.TargetWorkspaceId == workspaceId).ToList());

        public Task<List<Promotion>> GetPendingByReviewerAsync(Guid reviewerId, CancellationToken ct = default)
            => Task.FromResult(_items.Where(p => p.Status == "pending").ToList());

        public Task<Promotion> AddAsync(Promotion promotion, CancellationToken ct = default)
        {
            _items.Add(promotion);
            return Task.FromResult(promotion);
        }

        public Task UpdateAsync(Promotion promotion, CancellationToken ct = default)
        {
            var idx = _items.FindIndex(p => p.Id == promotion.Id);
            if (idx >= 0) _items[idx] = promotion;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRunRepository : IRunRepository
    {
        private readonly List<Run> _items = new();

        public Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_items.First(r => r.Id == id));

        public Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(r => r.Id == id));

        public Task<List<Run>> ListAsync(RunFilters filters, CancellationToken ct = default)
            => Task.FromResult(_items.ToList());

        public Task<Run?> GetLatestByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
            => Task.FromResult(_items.Where(r => r.WorkspaceId == workspaceId).OrderByDescending(r => r.CreatedAt).FirstOrDefault());

        public Task<Run> AddAsync(Run run, CancellationToken ct = default)
        {
            _items.Add(run);
            return Task.FromResult(run);
        }

        public Task UpdateAsync(Run run, CancellationToken ct = default)
        {
            var idx = _items.FindIndex(r => r.Id == run.Id);
            if (idx >= 0) _items[idx] = run;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWorkspaceRepository : IWorkspaceRepository
    {
        private readonly List<WorkspaceEntity> _items = new();

        public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            _items.Add(workspace);
            return Task.FromResult(workspace);
        }

        public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(w => w.Id == id));

        public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
            => Task.FromResult(_items.ToList());

        public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            var idx = _items.FindIndex(w => w.Id == workspace.Id);
            if (idx >= 0) _items[idx] = workspace;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _items.RemoveAll(w => w.Id == id);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
            => Task.FromResult(_items.Any(w => w.Name == name));
    }

    private sealed class FakeEnvironmentConfigRepository : IEnvironmentConfigRepository
    {
        public EnvironmentConfig? Config { get; set; }

        public Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(Config);

        public Task<EnvironmentConfig> UpsertAsync(EnvironmentConfig config, CancellationToken ct = default)
        {
            Config = config;
            return Task.FromResult(config);
        }
    }

    private sealed class RecordingNotificationService : INotificationService
    {
        public List<NotificationEvent> Events { get; } = new();

        public Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default)
        {
            Events.Add(evt);
            return Task.CompletedTask;
        }

        public Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, bool unreadOnly = false, CancellationToken ct = default)
            => Task.FromResult(new List<Notification>());

        public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(0);
        public Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default) => Task.CompletedTask;
    }
}

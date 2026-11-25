using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class PromotionPipelineServiceTests
{
    // ---- InitiatePromotion (Requirements 8.1, 8.2, 8.7) ----

    [Fact]
    public async Task Initiate_CreatesTargetRunWithSameConfig_AndLinksChain()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun(terraformVersion: "1.7.2");
        var target = ctx.AddWorkspace("staging");

        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        // A new run was created in the target workspace using the same Terraform config version.
        var targetRun = Assert.Single(ctx.Runs.Added, r => r.Id != sourceRun.Id);
        Assert.Equal(target.Id, targetRun.WorkspaceId);
        Assert.Equal("1.7.2", targetRun.TerraformVersion);
        Assert.Equal(sourceRun.SourceRef, targetRun.SourceRef);

        // The promotion records the full chain via source and target run IDs.
        Assert.Equal(sourceRun.Id, promotion.SourceRunId);
        Assert.Equal(targetRun.Id, promotion.TargetRunId);
        Assert.Equal(sourceRun.WorkspaceId, promotion.SourceWorkspaceId);
        Assert.Equal("staging", promotion.TargetEnvironment);
        Assert.Equal("pending", promotion.Status);
    }

    [Fact]
    public async Task Initiate_ThrowsWhenSourceRunNotApplied()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        sourceRun.ApplyStatus = "failed";
        var target = ctx.AddWorkspace("staging");

        await Assert.ThrowsAsync<DomainValidationException>(
            () => ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator));
    }

    [Fact]
    public async Task Initiate_ThrowsWhenTargetWorkspaceMissing()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();

        await Assert.ThrowsAsync<DomainValidationException>(
            () => ctx.Service.InitiatePromotionAsync(sourceRun.Id, Guid.NewGuid(), ctx.Initiator));
    }

    [Fact]
    public async Task Initiate_ThrowsConflictWhenPendingPromotionExists()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("staging");

        await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        await Assert.ThrowsAsync<ConflictException>(
            () => ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator));
    }

    // ---- Development target auto-approves (Requirement 7.6 / 8.3) ----

    [Fact]
    public async Task Initiate_DevelopmentTarget_AutoApprovesAndTransitionsToApply()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("development");

        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        Assert.Equal("approved", promotion.Status);
        var targetRun = ctx.Runs.Added.Single(r => r.Id == promotion.TargetRunId);
        Assert.Equal(ExecutionMode.LocalApply, targetRun.ExecutionMode);
    }

    // ---- Approval gate (Requirements 8.3, 8.4, 8.5) ----

    [Fact]
    public async Task Approve_ProductionRequiresTwoApprovers_TransitionsOnlyWhenReached()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("production");
        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        var afterFirst = await ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid());
        Assert.Equal("pending", afterFirst.Status);

        var afterSecond = await ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid());
        Assert.Equal("approved", afterSecond.Status);

        var targetRun = ctx.Runs.Added.Single(r => r.Id == promotion.TargetRunId);
        Assert.Equal(ExecutionMode.LocalApply, targetRun.ExecutionMode);
        Assert.Equal("pending", targetRun.ApplyStatus);
    }

    [Fact]
    public async Task Approve_StagingRequiresOneApprover_TransitionsImmediately()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("staging");
        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        var result = await ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid());

        Assert.Equal("approved", result.Status);
    }

    [Fact]
    public async Task Approve_RejectsDuplicateReviewerDecision()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("production");
        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);
        var reviewer = Guid.NewGuid();

        await ctx.Service.ApproveAsync(promotion.Id, reviewer);

        await Assert.ThrowsAsync<DomainValidationException>(
            () => ctx.Service.ApproveAsync(promotion.Id, reviewer));
    }

    // ---- Approval request notification (Requirements 8.8, 2.4) ----

    [Fact]
    public async Task Initiate_StagingTarget_NotifiesReviewersOfPendingApproval()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("staging");

        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        Assert.Equal("pending", promotion.Status);
        var evt = Assert.Single(ctx.Notifications.Events, e => e.EventType == "promotion.approval_requested");
        Assert.Equal(promotion.Id, evt.ResourceId);
        Assert.Equal(target.Id, evt.WorkspaceId);
    }

    [Fact]
    public async Task Initiate_DevelopmentTarget_DoesNotRequestApproval()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("development");

        await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        Assert.DoesNotContain(ctx.Notifications.Events, e => e.EventType == "promotion.approval_requested");
    }

    // ---- Rejection (Requirement 8.6) ----

    [Fact]
    public async Task Reject_SetsRejectedStatus_AndNotifiesInitiatorWithReason()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("staging");
        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);

        var result = await ctx.Service.RejectAsync(promotion.Id, Guid.NewGuid(), "config drift detected");

        Assert.Equal("rejected", result.Status);
        // A staging promotion first emits an approval-request notification, then the rejection.
        var evt = Assert.Single(ctx.Notifications.Events, e => e.EventType == "promotion.rejected");
        Assert.Contains("config drift detected", evt.Message);
    }

    [Fact]
    public async Task Reject_ThrowsWhenPromotionNotPending()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("staging");
        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);
        await ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid()); // now approved

        await Assert.ThrowsAsync<DomainValidationException>(
            () => ctx.Service.RejectAsync(promotion.Id, Guid.NewGuid(), "too late"));
    }

    // ---- Promotion chain traceability (Requirement 8.7) ----

    [Fact]
    public async Task GetPromotionChain_ReturnsLinkedPromotionsInOrder()
    {
        var ctx = new TestContext();
        var devRun = ctx.AddAppliedSourceRun();
        var staging = ctx.AddWorkspace("staging");

        // dev -> staging
        var p1 = await ctx.Service.InitiatePromotionAsync(devRun.Id, staging.Id, ctx.Initiator);
        var stagingRun = ctx.Runs.Added.Single(r => r.Id == p1.TargetRunId);
        stagingRun.ApplyStatus = "success";

        // staging -> production
        var production = ctx.AddWorkspace("production");
        var p2 = await ctx.Service.InitiatePromotionAsync(stagingRun.Id, production.Id, ctx.Initiator);

        var chain = await ctx.Service.GetPromotionChainAsync(p1.Id);

        Assert.Equal(2, chain.Count);
        Assert.Equal(p1.Id, chain[0].Id);
        Assert.Equal(p2.Id, chain[1].Id);
    }

    // ---- ApprovalGateService ----

    [Fact]
    public async Task ApprovalGate_HasSufficientApprovals_ReflectsRequiredCount()
    {
        var ctx = new TestContext();
        var sourceRun = ctx.AddAppliedSourceRun();
        var target = ctx.AddWorkspace("production");
        var promotion = await ctx.Service.InitiatePromotionAsync(sourceRun.Id, target.Id, ctx.Initiator);
        var gate = new ApprovalGateService(ctx.Promotions, ctx.Workspaces, ctx.Environment);

        Assert.False(await gate.HasSufficientApprovalsAsync(promotion.Id));

        await ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid());
        await ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid());

        Assert.True(await gate.HasSufficientApprovalsAsync(promotion.Id));
    }

    // ---- Test harness ----

    private sealed class TestContext
    {
        public Guid Initiator { get; } = Guid.NewGuid();
        public Guid OrgId { get; } = Guid.NewGuid();

        public FakePromotionRepo Promotions { get; } = new();
        public FakeRunRepo Runs { get; } = new();
        public FakeWorkspaceRepo Workspaces { get; } = new();
        public FakeNotificationService Notifications { get; } = new();
        public IEnvironmentService Environment { get; }
        public PromotionPipelineService Service { get; }

        public TestContext()
        {
            Environment = new EnvironmentService(new FakeConfigRepo(), Workspaces);
            Service = new PromotionPipelineService(Promotions, Runs, Workspaces, Environment, Notifications);
        }

        public Run AddAppliedSourceRun(string terraformVersion = "1.6.0")
        {
            var run = new Run
            {
                Id = Guid.NewGuid(),
                WorkspaceId = Guid.NewGuid(),
                CorrelationId = Guid.NewGuid(),
                Environment = EnvironmentName.Dev,
                Status = RunStatus.Success,
                ExecutionMode = ExecutionMode.LocalApply,
                TerraformVersion = terraformVersion,
                SourceRef = new SourceReference("git-repo", "abc123"),
                InitiatedBy = Initiator.ToString(),
                CreatedAt = DateTime.UtcNow,
                ApplyStatus = "success"
            };
            Runs.Added.Add(run);
            return run;
        }

        public WorkspaceEntity AddWorkspace(string tier)
        {
            var ws = new WorkspaceEntity
            {
                Id = Guid.NewGuid(),
                OrganizationId = OrgId,
                Name = tier + "-ws",
                TerraformDirectoryPath = "/tmp",
                TfvarsFilePath = "/tmp/vars",
                EnvironmentName = tier,
                EnvironmentTier = tier
            };
            Workspaces.Items.Add(ws);
            return ws;
        }
    }

    private sealed class FakeConfigRepo : IEnvironmentConfigRepository
    {
        public Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult<EnvironmentConfig?>(null);

        public Task<EnvironmentConfig> UpsertAsync(EnvironmentConfig config, CancellationToken ct = default)
            => Task.FromResult(config);
    }

    private sealed class FakePromotionRepo : IPromotionRepository
    {
        public List<Promotion> Items { get; } = new();

        public Task<Promotion?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(p => p.Id == id));

        public Task<List<Promotion>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
            => Task.FromResult(Items
                .Where(p => p.SourceWorkspaceId == workspaceId || p.TargetWorkspaceId == workspaceId)
                .ToList());

        public Task<List<Promotion>> GetPendingByReviewerAsync(Guid reviewerId, CancellationToken ct = default)
            => Task.FromResult(Items.Where(p => p.Status == "pending").ToList());

        public Task<Promotion> AddAsync(Promotion promotion, CancellationToken ct = default)
        {
            Items.Add(promotion);
            return Task.FromResult(promotion);
        }

        public Task UpdateAsync(Promotion promotion, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FakeRunRepo : IRunRepository
    {
        public List<Run> Added { get; } = new();

        public Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default)
        {
            var run = Added.FirstOrDefault(r => r.Id == id);
            return run is null ? throw new NotFoundException("Run", id) : Task.FromResult(run);
        }

        public Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(r => r.Id == id));

        public Task<List<Run>> ListAsync(RunFilters filters, CancellationToken ct = default)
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

    private sealed class FakeWorkspaceRepo : IWorkspaceRepository
    {
        public List<WorkspaceEntity> Items { get; } = new();

        public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            Items.Add(workspace);
            return Task.FromResult(workspace);
        }

        public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(w => w.Id == id));

        public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
            => Task.FromResult(Items.ToList());

        public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Items.RemoveAll(w => w.Id == id);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
            => Task.FromResult(Items.Any(w => w.Name == name));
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

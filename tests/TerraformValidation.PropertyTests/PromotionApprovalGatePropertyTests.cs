using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 13: Promotion Approval Gate
///
/// For any promotion targeting a staging or production workspace, it SHALL require approval
/// from at least the configured minimum number of reviewers before transitioning to apply.
/// If any reviewer rejects, the promotion status SHALL become "rejected". The promotion SHALL
/// always record the source and target run IDs for traceability.
///
/// Component under test: PromotionPipelineService (with EnvironmentService approval gates).
///
/// Validates: Requirements 8.3, 8.5, 8.6, 8.7
/// </summary>
public class PromotionApprovalGatePropertyTests
{
    /// <summary>
    /// 8.3 + 8.5 + 8.7: staging/production promotions stay "pending" until the configured
    /// minimum number of reviewers approve, only then does the target run transition to apply.
    /// Source and target run IDs are always recorded for traceability.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property StagingProduction_RequiresConfiguredApprovers_BeforeTransitioningToApply()
    {
        var gen =
            from tier in Gen.Elements("staging", "production")
            from required in Gen.Choose(1, 5)
            select (tier, required);

        return Prop.ForAll(Arb.From(gen), input =>
        {
            var (tier, required) = input;
            var ctx = new Harness(required);
            var source = ctx.AddAppliedSourceRun();
            var target = ctx.AddWorkspace(tier);

            var promotion = ctx.Service
                .InitiatePromotionAsync(source.Id, target.Id, ctx.Initiator)
                .GetAwaiter().GetResult();

            // 8.7: traceability — the source and target run IDs are always recorded.
            if (promotion.SourceRunId != source.Id) return false;
            if (promotion.TargetRunId is not { } targetRunId) return false;

            // 8.3: staging/production start pending and MUST NOT be applied yet.
            if (promotion.Status != "pending") return false;
            var runAfterInit = ctx.Runs.Added.Single(r => r.Id == targetRunId);
            if (runAfterInit.ExecutionMode == ExecutionMode.LocalApply) return false;

            // 8.5: collect approvals one distinct reviewer at a time. The gate only opens
            // (status "approved" + run transitioned to apply) once the required count is reached.
            for (var i = 1; i <= required; i++)
            {
                var result = ctx.Service
                    .ApproveAsync(promotion.Id, Guid.NewGuid())
                    .GetAwaiter().GetResult();
                var run = ctx.Runs.Added.Single(r => r.Id == targetRunId);

                if (i < required)
                {
                    // Not enough approvals yet: gate stays closed.
                    if (result.Status != "pending") return false;
                    if (run.ExecutionMode == ExecutionMode.LocalApply) return false;
                }
                else
                {
                    // Final required approval: gate opens and the run moves to apply.
                    if (result.Status != "approved") return false;
                    if (run.ExecutionMode != ExecutionMode.LocalApply) return false;
                }
            }

            return true;
        });
    }

    /// <summary>
    /// 8.6: if any reviewer rejects (even after some approvals but before the gate opens),
    /// the promotion becomes "rejected" and the target run is never transitioned to apply.
    /// Traceability (8.7) is preserved.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property AnyRejection_MarksPromotionRejected_AndNeverTransitionsToApply()
    {
        var gen =
            from tier in Gen.Elements("staging", "production")
            from required in Gen.Choose(1, 5)
            from priorApprovals in Gen.Choose(0, required - 1)
            select (tier, required, priorApprovals);

        return Prop.ForAll(Arb.From(gen), input =>
        {
            var (tier, required, priorApprovals) = input;
            var ctx = new Harness(required);
            var source = ctx.AddAppliedSourceRun();
            var target = ctx.AddWorkspace(tier);

            var promotion = ctx.Service
                .InitiatePromotionAsync(source.Id, target.Id, ctx.Initiator)
                .GetAwaiter().GetResult();

            if (promotion.TargetRunId is not { } targetRunId) return false;

            // Apply fewer approvals than required so the gate is still closed.
            for (var i = 0; i < priorApprovals; i++)
            {
                ctx.Service.ApproveAsync(promotion.Id, Guid.NewGuid()).GetAwaiter().GetResult();
            }

            var result = ctx.Service
                .RejectAsync(promotion.Id, Guid.NewGuid(), "rejected by property test")
                .GetAwaiter().GetResult();

            // 8.6: rejection marks the promotion "rejected".
            if (result.Status != "rejected") return false;

            // The target run must never have been transitioned to apply.
            var run = ctx.Runs.Added.Single(r => r.Id == targetRunId);
            if (run.ExecutionMode == ExecutionMode.LocalApply) return false;

            // 8.7: traceability preserved regardless of outcome.
            if (result.SourceRunId != source.Id) return false;
            if (result.TargetRunId != targetRunId) return false;

            return true;
        });
    }

    // ---- Test harness ----

    private sealed class Harness
    {
        public Guid Initiator { get; } = Guid.NewGuid();
        public Guid OrgId { get; } = Guid.NewGuid();

        public FakePromotionRepo Promotions { get; } = new();
        public FakeRunRepo Runs { get; } = new();
        public FakeWorkspaceRepo Workspaces { get; } = new();
        public FakeNotificationService Notifications { get; } = new();
        public IEnvironmentService Environment { get; }
        public PromotionPipelineService Service { get; }

        public Harness(int requiredApprovers)
        {
            Environment = new EnvironmentService(new ConfigurableConfigRepo(requiredApprovers), Workspaces);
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
                Name = tier + "-ws-" + Guid.NewGuid().ToString("N"),
                TerraformDirectoryPath = "/tmp",
                TfvarsFilePath = "/tmp/vars",
                EnvironmentName = tier,
                EnvironmentTier = tier
            };
            Workspaces.Items.Add(ws);
            return ws;
        }
    }

    // Config repo returning a configurable minimum approver count for staging and production.
    private sealed class ConfigurableConfigRepo : IEnvironmentConfigRepository
    {
        private readonly int _requiredApprovers;

        public ConfigurableConfigRepo(int requiredApprovers) => _requiredApprovers = requiredApprovers;

        public Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult<EnvironmentConfig?>(new EnvironmentConfig
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                StagingRequiredApprovers = _requiredApprovers,
                ProductionRequiredApprovers = _requiredApprovers
            });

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

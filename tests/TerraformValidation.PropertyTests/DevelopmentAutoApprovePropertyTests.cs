using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 19: Development Workspace Auto-Approve
///
/// For any run in a workspace with environment tier "development", the plan-to-apply
/// transition SHALL NOT require approval (auto-approve enabled by default). Staging and
/// production tiers SHALL always require approval.
///
/// Component under test: EnvironmentService.RequiresApprovalAsync (used by PromotionPipelineService).
///
/// Validates: Requirements 7.6
/// </summary>
public class DevelopmentAutoApprovePropertyTests
{
    private static EnvironmentService CreateService() =>
        new(new NoopConfigRepo(), new NoopWorkspaceRepo());

    // Generates casing and surrounding-whitespace variants of a base tier word.
    // e.g. "development" -> "Development", "DEVELOPMENT", " deVELopment\t".
    private static Gen<string> TierVariants(string word)
    {
        Gen<string> acc = Gen.Constant(string.Empty);
        foreach (var ch in word)
        {
            var upper = char.ToUpperInvariant(ch);
            var lower = char.ToLowerInvariant(ch);
            var charGen = Gen.Elements(upper, lower);
            var previous = acc;
            acc = previous.SelectMany(prefix => charGen.Select(c => prefix + c));
        }

        var padding = Gen.Elements(string.Empty, " ", "  ", "\t", " \t");
        return acc.SelectMany(core =>
            padding.SelectMany(pre =>
                padding.Select(post => pre + core + post)));
    }

    [Property(MaxTest = 100)]
    public Property DevelopmentTier_NeverRequiresApproval()
    {
        var arb = Arb.From(TierVariants("development"));

        return Prop.ForAll(arb, tier =>
        {
            var service = CreateService();
            var requiresApproval = service.RequiresApprovalAsync(tier).GetAwaiter().GetResult();
            return requiresApproval == false;
        });
    }

    [Property(MaxTest = 100)]
    public Property StagingAndProductionTiers_AlwaysRequireApproval()
    {
        var gen = Gen.Elements("staging", "production").SelectMany(TierVariants);
        var arb = Arb.From(gen);

        return Prop.ForAll(arb, tier =>
        {
            var service = CreateService();
            var requiresApproval = service.RequiresApprovalAsync(tier).GetAwaiter().GetResult();
            return requiresApproval == true;
        });
    }

    // ---- Minimal no-op repositories (RequiresApprovalAsync does not touch persistence) ----

    private sealed class NoopConfigRepo : IEnvironmentConfigRepository
    {
        public Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult<EnvironmentConfig?>(null);

        public Task<EnvironmentConfig> UpsertAsync(EnvironmentConfig config, CancellationToken ct = default)
            => Task.FromResult(config);
    }

    private sealed class NoopWorkspaceRepo : IWorkspaceRepository
    {
        public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
            => Task.FromResult(workspace);

        public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<WorkspaceEntity?>(null);

        public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
            => Task.FromResult(new List<WorkspaceEntity>());

        public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
            => Task.FromResult(false);
    }
}

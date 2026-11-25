using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class EnvironmentServiceTests
{
    // ---- Lock timeout (Requirements 7.1, 7.2) ----

    [Theory]
    [InlineData("development", 10)]
    [InlineData("Development", 10)]
    [InlineData("staging", 60)]
    [InlineData("production", 60)]
    public async Task GetLockTimeout_ReturnsTierSpecificTimeout(string tier, int expectedMinutes)
    {
        var service = new EnvironmentService(new FakeConfigRepo(), new FakeWorkspaceRepo());

        var timeout = await service.GetLockTimeoutAsync(tier);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), timeout);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task GetLockTimeout_DefaultsToDevelopmentWhenTierMissing(string? tier)
    {
        var service = new EnvironmentService(new FakeConfigRepo(), new FakeWorkspaceRepo());

        var timeout = await service.GetLockTimeoutAsync(tier!);

        Assert.Equal(TimeSpan.FromMinutes(10), timeout);
    }

    // ---- Required approvers (defaults + configurable) ----

    [Fact]
    public async Task GetRequiredApprovers_UsesDefaultsWhenNoConfig()
    {
        var service = new EnvironmentService(new FakeConfigRepo(), new FakeWorkspaceRepo());

        Assert.Equal(0, await service.GetRequiredApproversAsync(Guid.NewGuid(), "development"));
        Assert.Equal(1, await service.GetRequiredApproversAsync(Guid.NewGuid(), "staging"));
        Assert.Equal(2, await service.GetRequiredApproversAsync(Guid.NewGuid(), "production"));
    }

    [Fact]
    public async Task GetRequiredApprovers_UsesConfiguredCounts()
    {
        var orgId = Guid.NewGuid();
        var configRepo = new FakeConfigRepo
        {
            Config = new EnvironmentConfig
            {
                OrganizationId = orgId,
                StagingRequiredApprovers = 3,
                ProductionRequiredApprovers = 5
            }
        };
        var service = new EnvironmentService(configRepo, new FakeWorkspaceRepo());

        Assert.Equal(3, await service.GetRequiredApproversAsync(orgId, "staging"));
        Assert.Equal(5, await service.GetRequiredApproversAsync(orgId, "production"));
    }

    // ---- Requires approval (Requirement 7.6) ----

    [Fact]
    public async Task RequiresApproval_FalseForDevelopment_TrueForOthers()
    {
        var service = new EnvironmentService(new FakeConfigRepo(), new FakeWorkspaceRepo());

        Assert.False(await service.RequiresApprovalAsync("development"));
        Assert.False(await service.RequiresApprovalAsync(""));
        Assert.True(await service.RequiresApprovalAsync("staging"));
        Assert.True(await service.RequiresApprovalAsync("production"));
    }

    // ---- Auto-release of expired development locks (Requirement 7.2) ----

    [Fact]
    public async Task ReleaseExpiredDevelopmentLocks_ReleasesOnlyExpiredDevLocks()
    {
        var workspaceRepo = new FakeWorkspaceRepo();

        var expiredDev = Locked("development", DateTime.UtcNow.AddMinutes(-11));
        var freshDev = Locked("development", DateTime.UtcNow.AddMinutes(-5));
        var expiredStaging = Locked("staging", DateTime.UtcNow.AddMinutes(-30));
        var unlockedDev = new WorkspaceEntity { Id = Guid.NewGuid(), EnvironmentTier = "development", IsLocked = false };

        workspaceRepo.Items.AddRange(new[] { expiredDev, freshDev, expiredStaging, unlockedDev });

        var service = new EnvironmentService(new FakeConfigRepo(), workspaceRepo);

        var released = await service.ReleaseExpiredDevelopmentLocksAsync();

        Assert.Equal(1, released);
        Assert.False(expiredDev.IsLocked);
        Assert.Null(expiredDev.LockedBy);
        Assert.Null(expiredDev.LockedAt);

        // Non-expired dev, expired staging (60 min timeout), and unlocked workspaces are untouched.
        Assert.True(freshDev.IsLocked);
        Assert.True(expiredStaging.IsLocked);
    }

    [Fact]
    public async Task ReleaseExpiredDevelopmentLocks_SkipsLockWithoutTimestamp()
    {
        var workspaceRepo = new FakeWorkspaceRepo();
        var noTimestamp = new WorkspaceEntity
        {
            Id = Guid.NewGuid(),
            EnvironmentTier = "development",
            IsLocked = true,
            LockedBy = "run-1",
            LockedAt = null
        };
        workspaceRepo.Items.Add(noTimestamp);

        var service = new EnvironmentService(new FakeConfigRepo(), workspaceRepo);

        var released = await service.ReleaseExpiredDevelopmentLocksAsync();

        Assert.Equal(0, released);
        Assert.True(noTimestamp.IsLocked);
    }

    private static WorkspaceEntity Locked(string tier, DateTime lockedAt) => new()
    {
        Id = Guid.NewGuid(),
        EnvironmentTier = tier,
        IsLocked = true,
        LockedBy = "run-" + Guid.NewGuid(),
        LockedAt = lockedAt
    };

    // ---- In-memory fakes ----

    private sealed class FakeConfigRepo : IEnvironmentConfigRepository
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
        {
            var query = environmentFilter is null
                ? Items
                : Items.Where(w => w.EnvironmentTier == environmentFilter).ToList();
            return Task.FromResult(query.ToList());
        }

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
}

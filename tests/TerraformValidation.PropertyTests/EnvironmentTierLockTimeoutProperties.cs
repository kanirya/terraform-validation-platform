using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 18: Environment Tier Lock Timeout Enforcement
///
/// For any workspace, the maximum lock timeout SHALL be 10 minutes for development,
/// 60 minutes for staging, and 60 minutes for production. Development workspace locks
/// that exceed the timeout SHALL be automatically released.
///
/// Component under test: EnvironmentService (Infrastructure).
/// Validates: Requirements 7.1, 7.2
/// </summary>
public class EnvironmentTierLockTimeoutProperties
{
    private static readonly TimeSpan DevTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan NonDevTimeout = TimeSpan.FromMinutes(60);

    // Tiers with mixed casing and surrounding whitespace. Empty/whitespace defaults to
    // "development" per Requirement 6.4, so those must also yield the development timeout.
    private static readonly string[] Tiers =
    {
        "development", "Development", "DEVELOPMENT", " development ",
        "staging", "Staging", "STAGING", " staging ",
        "production", "Production", "PRODUCTION", " production ",
        "", "   "
    };

    // Feature: enterprise-platform-complete, Property 18: Environment Tier Lock Timeout Enforcement
    // Validates: Requirements 7.1, 7.2
    [Property(MaxTest = 100)]
    public Property LockTimeout_Is10MinForDevelopment_60MinForStagingAndProduction()
    {
        var arb = Arb.From(Gen.Elements(Tiers));

        return Prop.ForAll(arb, tier =>
        {
            var service = new EnvironmentService(new FakeConfigRepo(), new FakeWorkspaceRepo());

            var actual = service.GetLockTimeoutAsync(tier).GetAwaiter().GetResult();

            var normalized = (tier ?? string.Empty).Trim().ToLowerInvariant();
            var isDevelopment = normalized.Length == 0 || normalized == "development";
            var expected = isDevelopment ? DevTimeout : NonDevTimeout;

            return actual == expected;
        });
    }

    // Feature: enterprise-platform-complete, Property 18: Environment Tier Lock Timeout Enforcement
    // Validates: Requirements 7.1, 7.2
    [Property(MaxTest = 100)]
    public Property ReleaseExpiredDevelopmentLocks_ReleasesOnlyExpiredDevLocks()
    {
        // Each workspace is characterised by tier, lock state, whether a lock timestamp exists,
        // and the lock age in minutes. These four dimensions cover the full input space.
        var scenarioGen =
            Gen.Elements("development", "Development", "staging", "production").SelectMany(tier =>
            Gen.Elements(true, false).SelectMany(locked =>
            Gen.Elements(true, false).SelectMany(hasTimestamp =>
            Gen.Choose(0, 120).Select(ageMinutes =>
                (tier, locked, hasTimestamp, ageMinutes)))));

        return Prop.ForAll(Arb.From(scenarioGen), scenario =>
        {
            var (tier, locked, hasTimestamp, ageMinutes) = scenario;

            var repo = new FakeWorkspaceRepo();
            var workspace = new WorkspaceEntity
            {
                Id = Guid.NewGuid(),
                Name = "ws",
                EnvironmentTier = tier,
                IsLocked = locked,
                LockedBy = locked ? "run-1" : null,
                LockedAt = (locked && hasTimestamp) ? DateTime.UtcNow.AddMinutes(-ageMinutes) : (DateTime?)null
            };
            repo.Items.Add(workspace);

            var service = new EnvironmentService(new FakeConfigRepo(), repo);

            var released = service.ReleaseExpiredDevelopmentLocksAsync().GetAwaiter().GetResult();

            var isDevelopment = tier.Trim().ToLowerInvariant() == "development";
            // A lock is released only when it is a locked development workspace with a
            // recorded timestamp whose age meets or exceeds the 10-minute dev timeout.
            var shouldRelease = locked && isDevelopment && hasTimestamp && ageMinutes >= 10;

            var expectedCount = shouldRelease ? 1 : 0;
            var stateOk = shouldRelease
                ? (!workspace.IsLocked && workspace.LockedAt is null && workspace.LockedBy is null)
                : (workspace.IsLocked == locked); // untouched when it should not be released

            return released == expectedCount && stateOk;
        });
    }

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

using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class RetentionCleanupServiceTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    // ---- Retention period configuration (Requirements 24.2, 24.4) ----

    [Theory]
    [InlineData(30, true)]
    [InlineData(60, true)]
    [InlineData(90, true)]
    [InlineData(180, true)]
    [InlineData(365, true)]
    [InlineData(-1, true)] // indefinite sentinel
    [InlineData(45, false)]
    [InlineData(0, false)]
    public void IsAllowedRetentionPeriod_AcceptsConfigurablePeriodsAndIndefinite(int days, bool expected)
    {
        var service = CreateService(out _, out _);
        Assert.Equal(expected, service.IsAllowedRetentionPeriod(days));
    }

    [Fact]
    public void DefaultRetentionDays_IsNinety()
    {
        var service = CreateService(out _, out _);
        Assert.Equal(90, service.DefaultRetentionDays);
    }

    [Fact]
    public void ResolveRetentionDays_FallsBackToDefaultWhenNoPolicyConfigured()
    {
        Assert.Equal(90, RetentionCleanupService.ResolveRetentionDays(null));
        Assert.Equal(30, RetentionCleanupService.ResolveRetentionDays(30));
    }

    // ---- Deletion decision (Requirements 24.3, Property 16) ----

    [Fact]
    public void ShouldDelete_ReturnsTrueForEntriesOlderThanRetention()
    {
        var old = Now.AddDays(-91);
        Assert.True(RetentionCleanupService.ShouldDelete(old, Now, 90));
    }

    [Fact]
    public void ShouldDelete_ReturnsFalseForEntriesWithinRetention()
    {
        var recent = Now.AddDays(-30);
        Assert.False(RetentionCleanupService.ShouldDelete(recent, Now, 90));
    }

    [Fact]
    public void ShouldDelete_NeverDeletesUnderIndefiniteRetention()
    {
        var veryOld = Now.AddYears(-10);
        Assert.False(RetentionCleanupService.ShouldDelete(veryOld, Now, RetentionCleanupService.IndefiniteRetention));
    }

    // ---- Cleanup pass (Requirements 24.3, 24.4, 24.6) ----

    [Fact]
    public async Task RunCleanupAsync_DeletesUsingResolvedRetentionPerOrganization()
    {
        var orgWithPolicy = Guid.NewGuid();   // configured 30 days
        var orgWithoutPolicy = Guid.NewGuid(); // default 90 days

        var audit = new FakeAuditRepository(new List<Guid?> { orgWithPolicy, orgWithoutPolicy });
        var policies = new FakeRetentionPolicyRepository(new List<RetentionPolicy>
        {
            new() { OrganizationId = orgWithPolicy, RetentionDays = 30 }
        });

        var service = new RetentionCleanupService(audit, policies, NullLogger<RetentionCleanupService>.Instance);
        var result = await service.RunCleanupAsync();

        Assert.Equal(2, result.OrganizationsEvaluated);
        // Both orgs had a finite retention, so a delete call is made for each.
        Assert.Equal(30, audit.RequestedRetentionByOrg[orgWithPolicy]);
        Assert.Equal(90, audit.RequestedRetentionByOrg[orgWithoutPolicy]);
    }

    [Fact]
    public async Task RunCleanupAsync_SkipsOrganizationsWithIndefiniteRetention()
    {
        var org = Guid.NewGuid();
        var audit = new FakeAuditRepository(new List<Guid?> { org });
        var policies = new FakeRetentionPolicyRepository(new List<RetentionPolicy>
        {
            new() { OrganizationId = org, RetentionDays = RetentionCleanupService.IndefiniteRetention }
        });

        var service = new RetentionCleanupService(audit, policies, NullLogger<RetentionCleanupService>.Instance);
        var result = await service.RunCleanupAsync();

        Assert.Equal(1, result.OrganizationsEvaluated);
        Assert.Equal(0, result.OrganizationsCleaned);
        Assert.Empty(audit.RequestedRetentionByOrg); // no delete attempted for indefinite retention
    }

    private static RetentionCleanupService CreateService(
        out FakeAuditRepository audit,
        out FakeRetentionPolicyRepository policies)
    {
        audit = new FakeAuditRepository(new List<Guid?>());
        policies = new FakeRetentionPolicyRepository(new List<RetentionPolicy>());
        return new RetentionCleanupService(audit, policies, NullLogger<RetentionCleanupService>.Instance);
    }

    private sealed class FakeAuditRepository : IAuditRepository
    {
        private readonly List<Guid?> _orgIds;

        // Records the retention period (in days) implied by the cutoff passed to each delete call.
        // Org-less entries (null) are keyed under Guid.Empty.
        public Dictionary<Guid, int> RequestedRetentionByOrg { get; } = new();

        public FakeAuditRepository(List<Guid?> orgIds) => _orgIds = orgIds;

        public Task<List<Guid?>> GetDistinctOrganizationIdsAsync(CancellationToken ct = default) =>
            Task.FromResult(_orgIds);

        public Task<int> DeleteOlderThanForOrgAsync(Guid? organizationId, DateTime cutoff, CancellationToken ct = default)
        {
            var days = (int)Math.Round((DateTime.UtcNow - cutoff).TotalDays);
            RequestedRetentionByOrg[organizationId ?? Guid.Empty] = days;
            return Task.FromResult(1);
        }

        public Task AddAsync(AuditEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task<List<AuditEntry>> QueryAsync(Domain.Models.AuditFilters filters, CancellationToken ct = default) => Task.FromResult(new List<AuditEntry>());
        public Task<List<AuditEntry>> GetRecentAsync(int count, CancellationToken ct = default) => Task.FromResult(new List<AuditEntry>());
        public Task<AuditEntry?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<AuditEntry?>(null);
        public Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FakeRetentionPolicyRepository : IRetentionPolicyRepository
    {
        private readonly List<RetentionPolicy> _policies;

        public FakeRetentionPolicyRepository(List<RetentionPolicy> policies) => _policies = policies;

        public Task<List<RetentionPolicy>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(_policies);
        public Task<RetentionPolicy?> GetByOrgAsync(Guid orgId, CancellationToken ct = default) =>
            Task.FromResult(_policies.FirstOrDefault(p => p.OrganizationId == orgId));
        public Task<RetentionPolicy> UpsertAsync(RetentionPolicy policy, CancellationToken ct = default) => Task.FromResult(policy);
    }
}

using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="CostEstimationController"/> — the Cost Estimation API (Requirement 30).
/// Verifies per-run cost breakdown retrieval (30.1, 30.6), the unavailable 200 response (30.5),
/// workspace cost history (30.2), pricing-cache status with coverage percentage (30.3), the
/// admin-only pricing refresh (30.4), and that read endpoints stay accessible to viewers.
/// Uses hand-written fakes rather than a DbContext-backed repository to avoid the EF InMemory
/// provider limitation around JsonDocument-mapped columns.
/// </summary>
public class CostEstimationControllerTests
{
    private static CostEstimationController NewController(
        FakeCostEstimatorService? svc = null,
        FakeCostEstimateRepository? repo = null)
    {
        return new CostEstimationController(
            svc ?? new FakeCostEstimatorService(),
            repo ?? new FakeCostEstimateRepository())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static object? GetProp(object obj, string name)
        => obj.GetType().GetProperty(name)?.GetValue(obj);

    // -------------------------------------------------------------------
    // GET /runs/{runId}/cost-estimate (30.1, 30.6)
    // -------------------------------------------------------------------

    [Fact]
    public async Task GetEstimate_ReturnsBreakdownWithRequiredFields()
    {
        var runId = Guid.NewGuid();
        var estimate = new CostEstimate
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            Status = "available",
            TotalMonthlyCost = 150.50m,
            PreviousMonthlyCost = 100.00m,
            DeltaMonthlyCost = 50.50m,
            CreatedAt = DateTime.UtcNow,
            Resources = new List<ResourceCostItem>
            {
                new() { Id = Guid.NewGuid(), Address = "aws_instance.web", ResourceType = "aws_instance", MonthlyCost = 150.50m, PreviousCost = 100.00m, DeltaType = "modify" }
            }
        };
        var repo = new FakeCostEstimateRepository();
        repo.ByRun[runId] = estimate;
        var controller = NewController(repo: repo);

        var result = await controller.GetEstimate(runId, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = ok.Value!;
        Assert.Equal("available", GetProp(body, "status"));
        Assert.Equal(150.50m, GetProp(body, "totalMonthlyCost"));
        Assert.Equal(100.00m, GetProp(body, "previousMonthlyCost"));
        Assert.Equal(50.50m, GetProp(body, "deltaMonthlyCost"));

        var resources = (System.Collections.IEnumerable)GetProp(body, "resources")!;
        var first = resources.Cast<object>().Single();
        Assert.Equal("aws_instance.web", GetProp(first, "address"));
        Assert.Equal("aws_instance", GetProp(first, "resourceType"));
        Assert.Equal(150.50m, GetProp(first, "monthlyCost"));
        Assert.Equal("modify", GetProp(first, "deltaType"));
    }

    [Fact]
    public async Task GetEstimate_PricingMissing_Returns200WithUnavailableStatusAndReason()
    {
        var runId = Guid.NewGuid();
        var repo = new FakeCostEstimateRepository();
        repo.ByRun[runId] = new CostEstimate
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            Status = CostBreakdown.StatusUnavailable,
            UnavailableReason = "Pricing data unavailable",
            TotalMonthlyCost = 0m,
            CreatedAt = DateTime.UtcNow
        };
        var controller = NewController(repo: repo);

        var result = await controller.GetEstimate(runId, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(200, ok.StatusCode ?? 200);
        Assert.Equal("unavailable", GetProp(ok.Value!, "status"));
        Assert.Equal("Pricing data unavailable", GetProp(ok.Value!, "reason"));
    }

    [Fact]
    public async Task GetEstimate_NotFound_ReturnsNotFound()
    {
        var controller = NewController();

        var result = await controller.GetEstimate(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // -------------------------------------------------------------------
    // GET /workspaces/{id}/cost-history (30.2)
    // -------------------------------------------------------------------

    [Fact]
    public async Task GetHistory_ReturnsEstimatesForWorkspace()
    {
        var workspaceId = Guid.NewGuid();
        var svc = new FakeCostEstimatorService();
        svc.History.Add(new CostEstimate { Id = Guid.NewGuid(), RunId = Guid.NewGuid(), TotalMonthlyCost = 10m, CreatedAt = DateTime.UtcNow });
        svc.History.Add(new CostEstimate { Id = Guid.NewGuid(), RunId = Guid.NewGuid(), TotalMonthlyCost = 20m, CreatedAt = DateTime.UtcNow });
        var controller = NewController(svc: svc);

        var result = await controller.GetHistory(workspaceId, 5, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(workspaceId, svc.LastWorkspaceId);
        Assert.Equal(5, svc.LastRecentRuns);
        var estimates = ((System.Collections.IEnumerable)GetProp(ok.Value!, "estimates")!).Cast<object>().ToList();
        Assert.Equal(2, estimates.Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(500, 100)]
    public async Task GetHistory_ClampsRecentRunsToValidRange(int requested, int expected)
    {
        var svc = new FakeCostEstimatorService();
        var controller = NewController(svc: svc);

        await controller.GetHistory(Guid.NewGuid(), requested, default);

        Assert.Equal(expected, svc.LastRecentRuns);
    }

    // -------------------------------------------------------------------
    // GET /cost/pricing-status (30.3)
    // -------------------------------------------------------------------

    [Fact]
    public async Task GetPricingStatus_ReturnsCoveragePercentageAndMissingTypes()
    {
        var svc = new FakeCostEstimatorService
        {
            CacheStatus = new PricingCacheStatus(
                LastUpdated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CachedResourceTypes: 3,
                TotalResourceTypes: 4,
                MissingTypes: new List<string> { "aws_ecs_service" })
        };
        var controller = NewController(svc: svc);

        var result = await controller.GetPricingStatus(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(75m, GetProp(ok.Value!, "coveragePercentage"));
        Assert.Equal(3, GetProp(ok.Value!, "cachedResourceTypes"));
        Assert.Equal(4, GetProp(ok.Value!, "totalResourceTypes"));
        var missing = ((System.Collections.IEnumerable)GetProp(ok.Value!, "missingTypes")!).Cast<string>().ToList();
        Assert.Equal(new[] { "aws_ecs_service" }, missing);
    }

    [Fact]
    public async Task GetPricingStatus_NoResourceTypes_ReturnsZeroCoverageWithoutDivideByZero()
    {
        var svc = new FakeCostEstimatorService
        {
            CacheStatus = new PricingCacheStatus(DateTime.UtcNow, 0, 0, new List<string>())
        };
        var controller = NewController(svc: svc);

        var result = await controller.GetPricingStatus(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(0m, GetProp(ok.Value!, "coveragePercentage"));
    }

    // -------------------------------------------------------------------
    // POST /cost/refresh-pricing (30.4)
    // -------------------------------------------------------------------

    [Fact]
    public async Task RefreshPricing_InvokesServiceAndReturnsOk()
    {
        var svc = new FakeCostEstimatorService();
        var controller = NewController(svc: svc);

        var result = await controller.RefreshPricing(default);

        Assert.IsType<OkObjectResult>(result);
        Assert.True(svc.RefreshCalled);
    }

    [Fact]
    public void RefreshPricing_RequiresAdminOnlyPolicy()
    {
        var method = typeof(CostEstimationController).GetMethod(nameof(CostEstimationController.RefreshPricing))!;
        var attr = method.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(attr);
        Assert.Equal("AdminOnly", attr!.Policy);
    }

    [Theory]
    [InlineData(nameof(CostEstimationController.GetEstimate))]
    [InlineData(nameof(CostEstimationController.GetHistory))]
    [InlineData(nameof(CostEstimationController.GetPricingStatus))]
    public void ReadEndpoints_RequireViewerOrAbovePolicy(string methodName)
    {
        var method = typeof(CostEstimationController).GetMethod(methodName)!;
        var attr = method.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(attr);
        Assert.Equal("ViewerOrAbove", attr!.Policy);
    }

    // -------------------------------------------------------------------
    // In-memory fakes
    // -------------------------------------------------------------------

    private sealed class FakeCostEstimatorService : ICostEstimatorService
    {
        public List<CostEstimate> History { get; } = new();
        public PricingCacheStatus CacheStatus { get; set; } = new(DateTime.UtcNow, 0, 0, new List<string>());
        public bool RefreshCalled { get; private set; }
        public Guid LastWorkspaceId { get; private set; }
        public int LastRecentRuns { get; private set; }

        public Task<CostBreakdown> EstimateAsync(Guid runId, string planJson, CancellationToken ct = default)
            => throw new NotImplementedException();

        public Task<List<CostEstimate>> GetHistoryAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
        {
            LastWorkspaceId = workspaceId;
            LastRecentRuns = recentRuns;
            return Task.FromResult(History);
        }

        public Task RefreshPricingCacheAsync(CancellationToken ct = default)
        {
            RefreshCalled = true;
            return Task.CompletedTask;
        }

        public Task<PricingCacheStatus> GetCacheStatusAsync(CancellationToken ct = default)
            => Task.FromResult(CacheStatus);
    }

    private sealed class FakeCostEstimateRepository : ICostEstimateRepository
    {
        public Dictionary<Guid, CostEstimate> ByRun { get; } = new();

        public Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
            => Task.FromResult(ByRun.TryGetValue(runId, out var e) ? e : null);

        public Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
            => Task.FromResult(ByRun.Values.ToList());

        public Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default)
        {
            ByRun[estimate.RunId] = estimate;
            return Task.FromResult(estimate);
        }
    }
}

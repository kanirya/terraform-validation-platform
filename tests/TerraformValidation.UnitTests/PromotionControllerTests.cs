using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="PromotionController"/> covering the Promotion Pipeline API
/// surface (Requirement 27). Exception-to-status mapping (400/403/404/409) is handled by the
/// global ExceptionHandlingMiddleware, so these tests focus on controller routing behaviour:
/// argument forwarding, authenticated-user resolution, and not-found handling.
/// </summary>
public class PromotionControllerTests
{
    // ---- Initiate: POST /api/v1/workspaces/{id}/promote (Req 27.1) ----

    [Fact]
    public async Task Initiate_ReturnsOkWithPromotion_AndForwardsInitiatorId()
    {
        var svc = new FakePromotionService();
        var userId = Guid.NewGuid();
        var controller = BuildController(svc, userId);
        var targetWorkspaceId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();

        var result = await controller.Initiate(sourceId, new InitiatePromotionRequest(targetWorkspaceId), default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var promotion = Assert.IsType<Promotion>(ok.Value);
        Assert.Equal(userId, svc.LastInitiatedBy);
        Assert.Equal(targetWorkspaceId, svc.LastTargetWorkspaceId);
        Assert.Equal(sourceId, svc.LastSourceId);
        Assert.Equal("pending", promotion.Status);
    }

    [Fact]
    public async Task Initiate_ReturnsUnauthorized_WhenNoUserClaim()
    {
        var svc = new FakePromotionService();
        var controller = BuildController(svc, userId: null);

        var result = await controller.Initiate(Guid.NewGuid(), new InitiatePromotionRequest(Guid.NewGuid()), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // ---- GetStatus: GET /api/v1/promotions/{id} (Req 27.2) ----

    [Fact]
    public async Task GetStatus_ReturnsOkWithChain_WhenPromotionExists()
    {
        var svc = new FakePromotionService();
        var promotionId = Guid.NewGuid();
        svc.Chain = new List<Promotion> { new() { Id = promotionId, Status = "pending" } };
        var controller = BuildController(svc, Guid.NewGuid());

        var result = await controller.GetStatus(promotionId, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var chain = Assert.IsType<List<Promotion>>(ok.Value);
        Assert.Single(chain);
    }

    [Fact]
    public async Task GetStatus_ReturnsNotFound_WhenChainEmpty()
    {
        var svc = new FakePromotionService { Chain = new List<Promotion>() };
        var controller = BuildController(svc, Guid.NewGuid());

        var result = await controller.GetStatus(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- Approve: POST /api/v1/promotions/{id}/approve (Req 27.3) ----

    [Fact]
    public async Task Approve_ReturnsOk_AndForwardsApproverId()
    {
        var svc = new FakePromotionService();
        var userId = Guid.NewGuid();
        var controller = BuildController(svc, userId);
        var promotionId = Guid.NewGuid();

        var result = await controller.Approve(promotionId, default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(userId, svc.LastApproverId);
        Assert.Equal(promotionId, svc.LastPromotionId);
    }

    [Fact]
    public async Task Approve_ReturnsUnauthorized_WhenNoUserClaim()
    {
        var svc = new FakePromotionService();
        var controller = BuildController(svc, userId: null);

        var result = await controller.Approve(Guid.NewGuid(), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // ---- Reject: POST /api/v1/promotions/{id}/reject (Req 27.4) ----

    [Fact]
    public async Task Reject_ReturnsOk_AndForwardsReason()
    {
        var svc = new FakePromotionService();
        var userId = Guid.NewGuid();
        var controller = BuildController(svc, userId);
        var promotionId = Guid.NewGuid();

        var result = await controller.Reject(promotionId, new RejectPromotionRequest("config drift"), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(userId, svc.LastRejecterId);
        Assert.Equal("config drift", svc.LastRejectReason);
    }

    [Fact]
    public async Task Reject_ForwardsEmptyReason_WhenBodyNull()
    {
        var svc = new FakePromotionService();
        var controller = BuildController(svc, Guid.NewGuid());

        var result = await controller.Reject(Guid.NewGuid(), null, default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(string.Empty, svc.LastRejectReason);
    }

    [Fact]
    public async Task Reject_ReturnsUnauthorized_WhenNoUserClaim()
    {
        var svc = new FakePromotionService();
        var controller = BuildController(svc, userId: null);

        var result = await controller.Reject(Guid.NewGuid(), new RejectPromotionRequest("x"), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // ---- Workspace history: GET /api/v1/workspaces/{id}/promotions (Req 27.5) ----

    [Fact]
    public async Task GetWorkspacePromotions_ReturnsOkWithHistory()
    {
        var svc = new FakePromotionService();
        var workspaceId = Guid.NewGuid();
        svc.WorkspacePromotions = new List<Promotion>
        {
            new() { Id = Guid.NewGuid(), Status = "approved" },
            new() { Id = Guid.NewGuid(), Status = "rejected" }
        };
        var controller = BuildController(svc, Guid.NewGuid());

        var result = await controller.GetWorkspacePromotions(workspaceId, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var history = Assert.IsType<List<Promotion>>(ok.Value);
        Assert.Equal(2, history.Count);
        Assert.Equal(workspaceId, svc.LastWorkspaceId);
    }

    // ---- Helpers ----

    private static PromotionController BuildController(IPromotionPipelineService svc, Guid? userId)
    {
        var controller = new PromotionController(svc);
        var identity = userId is { } id
            ? new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString()) }, "test")
            : new ClaimsIdentity();

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
        return controller;
    }

    private sealed class FakePromotionService : IPromotionPipelineService
    {
        public Guid LastSourceId { get; private set; }
        public Guid LastTargetWorkspaceId { get; private set; }
        public Guid LastInitiatedBy { get; private set; }
        public Guid LastPromotionId { get; private set; }
        public Guid LastApproverId { get; private set; }
        public Guid LastRejecterId { get; private set; }
        public string? LastRejectReason { get; private set; }
        public Guid LastWorkspaceId { get; private set; }

        public List<Promotion> Chain { get; set; } = new();
        public List<Promotion> WorkspacePromotions { get; set; } = new();

        public Task<Promotion> InitiatePromotionAsync(Guid sourceRunId, Guid targetWorkspaceId, Guid initiatedBy, CancellationToken ct = default)
        {
            LastSourceId = sourceRunId;
            LastTargetWorkspaceId = targetWorkspaceId;
            LastInitiatedBy = initiatedBy;
            return Task.FromResult(new Promotion { Id = Guid.NewGuid(), Status = "pending" });
        }

        public Task<Promotion> ApproveAsync(Guid promotionId, Guid approverId, CancellationToken ct = default)
        {
            LastPromotionId = promotionId;
            LastApproverId = approverId;
            return Task.FromResult(new Promotion { Id = promotionId, Status = "approved" });
        }

        public Task<Promotion> RejectAsync(Guid promotionId, Guid rejecterId, string reason, CancellationToken ct = default)
        {
            LastPromotionId = promotionId;
            LastRejecterId = rejecterId;
            LastRejectReason = reason;
            return Task.FromResult(new Promotion { Id = promotionId, Status = "rejected" });
        }

        public Task<List<Promotion>> GetPromotionChainAsync(Guid runId, CancellationToken ct = default)
        {
            LastPromotionId = runId;
            return Task.FromResult(Chain);
        }

        public Task<List<Promotion>> GetWorkspacePromotionsAsync(Guid workspaceId, CancellationToken ct = default)
        {
            LastWorkspaceId = workspaceId;
            return Task.FromResult(WorkspacePromotions);
        }
    }
}

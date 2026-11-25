using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class RunTriggerService : IRunTriggerService
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<RunTriggerService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;

    public RunTriggerService(
        PlatformDbContext db,
        ILogger<RunTriggerService> logger,
        IServiceScopeFactory scopeFactory)
    {
        _db = db;
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public async Task<RunTrigger> CreateAsync(Guid sourceWorkspaceId, Guid destinationWorkspaceId, Guid orgId, string createdBy, CancellationToken ct = default)
    {
        // Validate not self-reference
        if (sourceWorkspaceId == destinationWorkspaceId)
            throw new DomainValidationException("Source and destination cannot be the same workspace");

        // Validate both workspaces exist and belong to the same org
        var sourceWorkspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == sourceWorkspaceId, ct)
            ?? throw new NotFoundException("Workspace", sourceWorkspaceId);

        var destWorkspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == destinationWorkspaceId, ct)
            ?? throw new NotFoundException("Workspace", destinationWorkspaceId);

        if (sourceWorkspace.OrganizationId != orgId || destWorkspace.OrganizationId != orgId)
            throw new DomainValidationException("Both workspaces must belong to the same organization");

        // Validate no duplicate pair
        var duplicate = await _db.RunTriggers
            .AnyAsync(rt => rt.SourceWorkspaceId == sourceWorkspaceId
                && rt.DestinationWorkspaceId == destinationWorkspaceId, ct);

        if (duplicate)
            throw new ConflictException("A trigger already exists for this source-destination pair");

        // Validate no cycle (DFS)
        if (await WouldCreateCycleAsync(sourceWorkspaceId, destinationWorkspaceId, ct))
            throw new DomainValidationException($"Creating this trigger would create a cycle");

        var trigger = new RunTrigger
        {
            Id = Guid.NewGuid(),
            SourceWorkspaceId = sourceWorkspaceId,
            DestinationWorkspaceId = destinationWorkspaceId,
            OrganizationId = orgId,
            CreatedBy = createdBy,
            CreatedAt = DateTime.UtcNow
        };

        _db.RunTriggers.Add(trigger);
        await _db.SaveChangesAsync(ct);

        return trigger;
    }

    public async Task DeleteAsync(Guid triggerId, CancellationToken ct = default)
    {
        var trigger = await _db.RunTriggers.FindAsync(new object[] { triggerId }, ct)
            ?? throw new NotFoundException("RunTrigger", triggerId);

        _db.RunTriggers.Remove(trigger);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<RunTrigger>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
    {
        return await _db.RunTriggers
            .Where(rt => rt.SourceWorkspaceId == workspaceId || rt.DestinationWorkspaceId == workspaceId)
            .OrderBy(rt => rt.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<List<TriggerExecution>> GetExecutionsAsync(Guid triggerId, int page = 1, int pageSize = 10, CancellationToken ct = default)
    {
        return await _db.TriggerExecutions
            .Where(te => te.TriggerId == triggerId)
            .OrderByDescending(te => te.TriggeredAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
    }

    public async Task ExecuteTriggersForRunAsync(Guid sourceWorkspaceId, Guid sourceRunId, CancellationToken ct = default)
    {
        var triggers = await _db.RunTriggers
            .Where(rt => rt.SourceWorkspaceId == sourceWorkspaceId)
            .ToListAsync(ct);

        foreach (var trigger in triggers)
        {
            try
            {
                // Trigger a plan-only run on the destination workspace using a new scope to avoid circular DI
                using var scope = _scopeFactory.CreateScope();
                var workspaceService = scope.ServiceProvider.GetRequiredService<IWorkspaceService>();
                var destinationRunId = await workspaceService.TriggerRunAsync(trigger.DestinationWorkspaceId, ct);

                // Record the trigger execution
                var execution = new TriggerExecution
                {
                    Id = Guid.NewGuid(),
                    TriggerId = trigger.Id,
                    SourceRunId = sourceRunId,
                    DestinationRunId = destinationRunId,
                    TriggeredAt = DateTime.UtcNow,
                    Status = "triggered"
                };

                _db.TriggerExecutions.Add(execution);
                _logger.LogInformation(
                    "Triggered run {DestinationRunId} on workspace {DestinationWorkspaceId} from source run {SourceRunId}",
                    destinationRunId, trigger.DestinationWorkspaceId, sourceRunId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to trigger run on workspace {DestinationWorkspaceId} from source run {SourceRunId}",
                    trigger.DestinationWorkspaceId, sourceRunId);

                // Record failed execution
                var execution = new TriggerExecution
                {
                    Id = Guid.NewGuid(),
                    TriggerId = trigger.Id,
                    SourceRunId = sourceRunId,
                    DestinationRunId = Guid.Empty,
                    TriggeredAt = DateTime.UtcNow,
                    Status = "failed"
                };

                _db.TriggerExecutions.Add(execution);
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// DFS from destination to check if source is reachable — if so, adding
    /// source → destination would create a cycle.
    /// </summary>
    private async Task<bool> WouldCreateCycleAsync(Guid sourceWorkspaceId, Guid destinationWorkspaceId, CancellationToken ct)
    {
        // Load all triggers into memory for graph traversal
        var allTriggers = await _db.RunTriggers.ToListAsync(ct);

        // Build adjacency list: source → [destinations]
        var adjacency = new Dictionary<Guid, List<Guid>>();
        foreach (var trigger in allTriggers)
        {
            if (!adjacency.ContainsKey(trigger.SourceWorkspaceId))
                adjacency[trigger.SourceWorkspaceId] = new List<Guid>();
            adjacency[trigger.SourceWorkspaceId].Add(trigger.DestinationWorkspaceId);
        }

        // Add the proposed edge
        if (!adjacency.ContainsKey(sourceWorkspaceId))
            adjacency[sourceWorkspaceId] = new List<Guid>();
        adjacency[sourceWorkspaceId].Add(destinationWorkspaceId);

        // DFS from destination to see if we can reach source
        var visited = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(destinationWorkspaceId);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            if (current == sourceWorkspaceId)
                return true; // Cycle detected

            if (!visited.Add(current))
                continue;

            if (adjacency.TryGetValue(current, out var neighbors))
            {
                foreach (var neighbor in neighbors)
                {
                    if (!visited.Contains(neighbor))
                        stack.Push(neighbor);
                }
            }
        }

        return false;
    }
}

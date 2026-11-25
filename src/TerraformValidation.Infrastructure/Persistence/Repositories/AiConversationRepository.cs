using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class AiConversationRepository : IAiConversationRepository
{
    private readonly PlatformDbContext _db;

    public AiConversationRepository(PlatformDbContext db) => _db = db;

    public async Task<List<AiConversationMessage>> GetHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
    {
        return await _db.AiConversationMessages
            .Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
            .OrderBy(m => m.Timestamp)
            .ToListAsync(ct);
    }

    public async Task AddMessageAsync(AiConversationMessage message, CancellationToken ct = default)
    {
        _db.AiConversationMessages.Add(message);
        await _db.SaveChangesAsync(ct);
    }

    public async Task ClearHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
    {
        var messages = await _db.AiConversationMessages
            .Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
            .ToListAsync(ct);

        _db.AiConversationMessages.RemoveRange(messages);
        await _db.SaveChangesAsync(ct);
    }
}

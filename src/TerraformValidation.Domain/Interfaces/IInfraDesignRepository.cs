using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IInfraDesignRepository
{
    Task<InfraDesign?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<InfraDesign?> GetByIdWithGraphAsync(Guid id, CancellationToken ct = default);
    Task<List<InfraDesign>> GetByOrganizationAsync(Guid orgId, int offset = 0, int limit = 50, CancellationToken ct = default);
    Task<InfraDesign> AddAsync(InfraDesign design, CancellationToken ct = default);
    Task UpdateAsync(InfraDesign design, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task SaveGraphAsync(Guid designId, List<DesignNode> nodes, List<DesignEdge> edges, CancellationToken ct = default);
}

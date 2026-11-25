using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Application.Interfaces;

public interface IAuditLogger
{
    Task LogAsync(AuditEntry entry, CancellationToken ct = default);
    Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default);
}

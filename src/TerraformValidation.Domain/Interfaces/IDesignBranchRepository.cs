using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Repository over the <see cref="DesignBranch"/> entity. A branch is an independent,
/// editable line of a Design initialized from a source <see cref="DesignVersion"/>; edits
/// recorded on a branch are isolated from the source Design and sibling branches. Reads and
/// writes are org-scoped by the ambient RLS session. (Requirements 15.1, 15.2, 15.6)
/// </summary>
public interface IDesignBranchRepository
{
    /// <summary>Persists a new branch and returns the stored entity.</summary>
    Task<DesignBranch> AddAsync(DesignBranch branch, CancellationToken ct = default);

    /// <summary>Returns a single branch by id, or <c>null</c> when it does not exist.</summary>
    Task<DesignBranch?> GetByIdAsync(Guid branchId, CancellationToken ct = default);

    /// <summary>Returns every branch defined for a design.</summary>
    Task<List<DesignBranch>> GetByDesignAsync(Guid designId, CancellationToken ct = default);

    /// <summary>
    /// Persists changes to an existing branch (for example, advancing its head version after a
    /// new version is recorded on the branch). (Requirement 15.6)
    /// </summary>
    Task UpdateAsync(DesignBranch branch, CancellationToken ct = default);
}

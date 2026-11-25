namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Exposes the ambient organization context for the current request or worker scope. The value is
/// resolved from the authenticated JWT org claim (API path) or assigned explicitly by a worker
/// (background path), and is used to set the <c>app.current_org</c> session GUC that RLS policies
/// read (Requirements 10.1, 10.2, 10.3).
/// </summary>
public interface IOrgContextAccessor
{
    /// <summary>
    /// The current organization id, or <c>null</c> when no org context has been established
    /// (in which case org-scoped RLS predicates match no rows).
    /// </summary>
    Guid? CurrentOrg { get; }
}

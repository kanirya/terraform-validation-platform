namespace TerraformValidation.Domain.Entities;

/// <summary>
/// The billing-plan-defined limits for an organization on countable Studio resources.
/// One quota row per organization. (Requirements 22.6, 25.1)
/// </summary>
public class PlanQuota
{
    public Guid OrganizationId { get; set; }

    public int MaxDesigns { get; set; }
    public int MaxCollaboratorsPerDesign { get; set; }
    public int MaxPlugins { get; set; }
    public int MaxLibraryVersions { get; set; }
    public int MaxNodesPerDesign { get; set; }
}

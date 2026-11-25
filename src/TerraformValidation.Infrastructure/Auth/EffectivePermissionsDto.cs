namespace TerraformValidation.Infrastructure.Auth;

public record EffectivePermissionsDto(
    string AccessLevel,
    bool CanPlan,
    bool CanApply,
    bool CanDestroy,
    bool CanManageVariables,
    bool CanManageSettings,
    bool CanDelete,
    List<string> ContributingTeams
);

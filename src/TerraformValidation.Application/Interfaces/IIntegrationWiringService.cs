namespace TerraformValidation.Application.Interfaces;

public interface IIntegrationWiringService
{
    Task OnRunCompletedAsync(string runId, string workspaceId, string status);
    Task OnSsoLoginAsync(string email, string provider, IReadOnlyList<string> groups);
    Task OnPlanCompletedAsync(string runId);
    Task<string?> ResolvePrivateModuleAsync(string source, string version);
}

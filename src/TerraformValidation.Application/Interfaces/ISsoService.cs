using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface ISsoService
{
    Task<string> InitiateSamlLoginAsync(Guid orgId, CancellationToken ct = default);
    Task<SsoAuthResult> ProcessSamlCallbackAsync(string samlResponse, CancellationToken ct = default);
    Task<string> InitiateOidcLoginAsync(Guid orgId, CancellationToken ct = default);
    Task<SsoAuthResult> ProcessOidcCallbackAsync(string code, string state, CancellationToken ct = default);
    Task<bool> ValidateConfigAsync(SsoConfiguration config, CancellationToken ct = default);
}

public interface ISamlHandler
{
    Task<SamlAssertionResult> ValidateAssertionAsync(string samlResponse, SsoConfiguration config, CancellationToken ct = default);
}

public interface IOidcHandler
{
    Task<OidcTokenResult> ExchangeCodeAsync(string code, SsoConfiguration config, CancellationToken ct = default);
}

public interface IGroupMappingService
{
    Task SynchronizeGroupsAsync(Guid userId, Guid orgId, List<string> idpGroups, CancellationToken ct = default);
    Task<List<GroupMapping>> GetMappingsAsync(Guid orgId, CancellationToken ct = default);
    Task<GroupMapping> CreateMappingAsync(Guid orgId, string idpGroupName, Guid teamId, CancellationToken ct = default);
    Task DeleteMappingAsync(Guid id, CancellationToken ct = default);
}

public record SsoAuthResult(bool Success, AppUser? User, string? Error, string? Token);
public record SamlAssertionResult(bool IsValid, string? Email, string? FirstName, string? LastName, List<string> Groups, string? Error);
public record OidcTokenResult(bool IsValid, string? Email, string? FirstName, string? LastName, List<string> Groups, string? Error);

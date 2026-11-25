namespace TerraformValidation.Application.Interfaces;

public interface INotificationPreferenceService
{
    Task<Dictionary<string, bool>> GetPreferencesAsync(Guid userId, CancellationToken ct = default);
    Task UpdatePreferencesAsync(Guid userId, Dictionary<string, bool> preferences, CancellationToken ct = default);
}

using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class SsoConfigurationRepository : ISsoConfigurationRepository
{
    private readonly PlatformDbContext _db;

    public SsoConfigurationRepository(PlatformDbContext db) => _db = db;

    public async Task<SsoConfiguration?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.SsoConfigurations.FirstOrDefaultAsync(s => s.OrganizationId == orgId, ct);
    }

    public async Task<SsoConfiguration> UpsertAsync(SsoConfiguration config, CancellationToken ct = default)
    {
        var existing = await _db.SsoConfigurations
            .FirstOrDefaultAsync(s => s.OrganizationId == config.OrganizationId, ct);

        if (existing is not null)
        {
            existing.Protocol = config.Protocol;
            existing.Enabled = config.Enabled;
            existing.AutoProvisioningEnabled = config.AutoProvisioningEnabled;
            existing.DefaultRole = config.DefaultRole;
            existing.SamlEntityId = config.SamlEntityId;
            existing.SamlSsoUrl = config.SamlSsoUrl;
            existing.SamlCertificate = config.SamlCertificate;
            existing.SamlEmailAttribute = config.SamlEmailAttribute;
            existing.SamlFirstNameAttribute = config.SamlFirstNameAttribute;
            existing.SamlLastNameAttribute = config.SamlLastNameAttribute;
            existing.SamlGroupsAttribute = config.SamlGroupsAttribute;
            existing.OidcClientId = config.OidcClientId;
            existing.OidcClientSecret = config.OidcClientSecret;
            existing.OidcIssuerUrl = config.OidcIssuerUrl;
            existing.OidcScopes = config.OidcScopes;
            // Carry the envelope-encryption columns across too, otherwise an enveloped client secret
            // written over an existing row would lose its ciphertext and wrapped DEK (Req 12.5).
            ManagedSecretEnvelope.CopyTo(config, existing);
            existing.UpdatedAt = DateTime.UtcNow;
            _db.SsoConfigurations.Update(existing);
        }
        else
        {
            config.CreatedAt = DateTime.UtcNow;
            config.UpdatedAt = DateTime.UtcNow;
            _db.SsoConfigurations.Add(config);
            existing = config;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.SsoConfigurations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (entity is not null)
        {
            _db.SsoConfigurations.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }
}

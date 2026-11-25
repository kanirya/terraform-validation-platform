using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.IntegrationTests.CrossFeature;

/// <summary>
/// Cross-feature integration test for the SSO login flow (Requirement 18.2, 20.x, 21.x):
/// SAML/OIDC login → assertion/token validation → auto-provision → group sync.
///
/// Drives the real <see cref="SsoService"/> orchestration, the real
/// <see cref="GroupMappingService"/> against an in-memory <see cref="PlatformDbContext"/>, and a
/// real (in-memory) Redis substitute for the OIDC CSRF state nonce. The identity-provider seam
/// (SAML/OIDC handlers) and the canonical user-creation seam (<see cref="IAuthService"/>) are
/// faked so the test is deterministic and offline.
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Flow", "SsoLogin")]
public class SsoLoginFlowTests
{
    private static readonly Guid OrgId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid TeamEngineering = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000010");
    private static readonly Guid TeamAdmins = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000011");

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"sso-{Guid.NewGuid()}")
            .Options);

    private SsoService BuildService(
        PlatformDbContext db,
        FakeSamlHandler saml,
        FakeOidcHandler oidc,
        FakeAuthService auth,
        RecordingAuditLogger audit,
        FakeGroupMappingRepository mappingRepo,
        FakeSsoConfigRepository configRepo,
        IConnectionMultiplexer redis)
    {
        var groupMapping = new GroupMappingService(mappingRepo, db, audit, NullLogger<GroupMappingService>.Instance);
        return new SsoService(configRepo, saml, oidc, groupMapping, auth, db, redis, NullLogger<SsoService>.Instance);
    }

    private static string EncodeSaml() =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes("<samlp:Response xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\"/>"));

    [Fact]
    public async Task SamlLogin_FirstTime_AutoProvisionsUser_AndSyncsGroups()
    {
        using var db = NewDb();
        db.SsoConfigurations.Add(new SsoConfiguration
        {
            Id = Guid.NewGuid(), OrganizationId = OrgId, Protocol = "saml",
            Enabled = true, AutoProvisioningEnabled = true, DefaultRole = "member",
            SamlEntityId = "urn:platform", SamlSsoUrl = "https://idp.example.com/sso", SamlCertificate = "cert"
        });
        await db.SaveChangesAsync();

        var saml = new FakeSamlHandler(new SamlAssertionResult(
            true, "Alice@Example.com", "Alice", "Smith",
            new List<string> { "engineering", "admins" }, null));
        var auth = new FakeAuthService(db);
        var audit = new RecordingAuditLogger();
        var mappings = new FakeGroupMappingRepository(new()
        {
            Mapping("engineering", TeamEngineering),
            Mapping("admins", TeamAdmins)
        });

        var svc = BuildService(db, saml, new FakeOidcHandler(), auth, audit, mappings, new FakeSsoConfigRepository(), FakeRedis());

        var result = await svc.ProcessSamlCallbackAsync(EncodeSaml());

        Assert.True(result.Success);
        Assert.NotNull(result.User);

        // 20.x: the user was auto-provisioned with a normalized email under the SSO org.
        Assert.Equal("alice@example.com", result.User!.Email);
        Assert.Equal(1, auth.ProvisionCount);

        // 21.2: the user is a member of exactly the teams whose IDP groups appeared in the assertion.
        var teams = await db.TeamMembers.Where(tm => tm.UserId == result.User.Id).Select(tm => tm.TeamId).ToListAsync();
        Assert.Equal(new HashSet<Guid> { TeamEngineering, TeamAdmins }, teams.ToHashSet());

        // 21.7: every membership add is recorded in the audit log.
        Assert.Equal(2, audit.Entries.Count(e => e.Operation == "SsoGroupSync.TeamMemberAdded"));
    }

    [Fact]
    public async Task SamlLogin_ExistingUser_DoesNotReprovision_ButReconcilesGroups()
    {
        using var db = NewDb();
        db.SsoConfigurations.Add(new SsoConfiguration
        {
            Id = Guid.NewGuid(), OrganizationId = OrgId, Protocol = "saml",
            Enabled = true, AutoProvisioningEnabled = true, DefaultRole = "member",
            SamlEntityId = "urn:platform", SamlSsoUrl = "https://idp.example.com/sso", SamlCertificate = "cert"
        });

        var existing = new AppUser
        {
            Id = Guid.NewGuid(), Email = "bob@example.com", PasswordHash = "x", FullName = "Bob Jones",
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        db.Users.Add(existing);
        // Bob is currently in "admins" but the fresh assertion only lists "engineering".
        db.TeamMembers.Add(new TeamMember { Id = Guid.NewGuid(), TeamId = TeamAdmins, UserId = existing.Id, Role = "member", JoinedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var saml = new FakeSamlHandler(new SamlAssertionResult(
            true, "bob@example.com", "Bob", "Jones", new List<string> { "engineering" }, null));
        var auth = new FakeAuthService(db);
        var audit = new RecordingAuditLogger();
        var mappings = new FakeGroupMappingRepository(new()
        {
            Mapping("engineering", TeamEngineering),
            Mapping("admins", TeamAdmins)
        });

        var svc = BuildService(db, saml, new FakeOidcHandler(), auth, audit, mappings, new FakeSsoConfigRepository(), FakeRedis());

        var result = await svc.ProcessSamlCallbackAsync(EncodeSaml());

        Assert.True(result.Success);
        Assert.Equal(0, auth.ProvisionCount); // existing user matched, not re-provisioned

        // Membership reconciled: added to engineering, removed from admins (21.2 + 21.3).
        var teams = await db.TeamMembers.Where(tm => tm.UserId == existing.Id).Select(tm => tm.TeamId).ToListAsync();
        Assert.Equal(new HashSet<Guid> { TeamEngineering }, teams.ToHashSet());
        Assert.Equal(1, audit.Entries.Count(e => e.Operation == "SsoGroupSync.TeamMemberAdded"));
        Assert.Equal(1, audit.Entries.Count(e => e.Operation == "SsoGroupSync.TeamMemberRemoved"));
    }

    [Fact]
    public async Task SamlLogin_AutoProvisioningDisabled_AndUnknownUser_IsRejected()
    {
        using var db = NewDb();
        db.SsoConfigurations.Add(new SsoConfiguration
        {
            Id = Guid.NewGuid(), OrganizationId = OrgId, Protocol = "saml",
            Enabled = true, AutoProvisioningEnabled = false, DefaultRole = "member",
            SamlEntityId = "urn:platform", SamlSsoUrl = "https://idp.example.com/sso", SamlCertificate = "cert"
        });
        await db.SaveChangesAsync();

        var saml = new FakeSamlHandler(new SamlAssertionResult(
            true, "carol@example.com", "Carol", "Lee", new List<string>(), null));
        var auth = new FakeAuthService(db);
        var svc = BuildService(db, saml, new FakeOidcHandler(), auth, new RecordingAuditLogger(),
            new FakeGroupMappingRepository(new()), new FakeSsoConfigRepository(), FakeRedis());

        var result = await svc.ProcessSamlCallbackAsync(EncodeSaml());

        Assert.False(result.Success);
        Assert.Equal(0, auth.ProvisionCount);
    }

    [Fact]
    public async Task OidcLogin_RoundTripsStateNonce_ProvisionsUser_AndSyncsGroups()
    {
        using var db = NewDb();
        db.SsoConfigurations.Add(new SsoConfiguration
        {
            Id = Guid.NewGuid(), OrganizationId = OrgId, Protocol = "oidc",
            Enabled = true, AutoProvisioningEnabled = true, DefaultRole = "member",
            OidcClientId = "client-123", OidcIssuerUrl = "https://idp.example.com", OidcScopes = "openid profile email groups"
        });
        await db.SaveChangesAsync();

        var oidc = new FakeOidcHandler
        {
            Result = new OidcTokenResult(true, "dave@example.com", "Dave", "Park", new List<string> { "engineering" }, null)
        };
        var auth = new FakeAuthService(db);
        var audit = new RecordingAuditLogger();
        var mappings = new FakeGroupMappingRepository(new() { Mapping("engineering", TeamEngineering) });
        var configRepo = new FakeSsoConfigRepository();
        configRepo.Config = await db.SsoConfigurations.FirstAsync();

        var svc = BuildService(db, new FakeSamlHandler(null), oidc, auth, audit, mappings, configRepo, FakeRedis());

        // Initiate login: the service stores a CSRF state nonce in (fake) Redis and returns the
        // authorization URL carrying that state.
        var url = await svc.InitiateOidcLoginAsync(OrgId);
        var state = ExtractState(url);
        Assert.False(string.IsNullOrEmpty(state));

        // Complete the callback with the same state — the nonce must validate against Redis.
        var result = await svc.ProcessOidcCallbackAsync("auth-code", state);

        Assert.True(result.Success);
        Assert.Equal("dave@example.com", result.User!.Email);
        var teams = await db.TeamMembers.Where(tm => tm.UserId == result.User.Id).Select(tm => tm.TeamId).ToListAsync();
        Assert.Equal(new HashSet<Guid> { TeamEngineering }, teams.ToHashSet());
    }

    [Fact]
    public async Task OidcCallback_WithUnknownState_IsRejected()
    {
        using var db = NewDb();
        var svc = BuildService(db, new FakeSamlHandler(null), new FakeOidcHandler(), new FakeAuthService(db),
            new RecordingAuditLogger(), new FakeGroupMappingRepository(new()), new FakeSsoConfigRepository(), FakeRedis());

        var result = await svc.ProcessOidcCallbackAsync("auth-code", "never-issued-state");

        Assert.False(result.Success);
    }

    private static string ExtractState(string url)
    {
        const string marker = "state=";
        var idx = url.IndexOf(marker, StringComparison.Ordinal);
        return idx < 0 ? string.Empty : Uri.UnescapeDataString(url[(idx + marker.Length)..]);
    }

    private static GroupMapping Mapping(string group, Guid teamId) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = OrgId, IdpGroupName = group, TeamId = teamId, CreatedAt = DateTime.UtcNow
    };

    // ---- in-memory Redis substitute (only the string-nonce operations SsoService uses) ----

    private static IConnectionMultiplexer FakeRedis()
    {
        var store = new Dictionary<string, string>();

        var database = InterceptProxy.Create<IDatabase>((method, args) =>
        {
            switch (method.Name)
            {
                case "StringSetAsync":
                    store[args![0]!.ToString()!] = args[1]!.ToString()!;
                    return Task.FromResult(true);
                case "StringGetDeleteAsync":
                {
                    var key = args![0]!.ToString()!;
                    if (store.TryGetValue(key, out var value))
                    {
                        store.Remove(key);
                        return Task.FromResult((RedisValue)value);
                    }
                    return Task.FromResult(RedisValue.Null);
                }
                default:
                    return InterceptProxy.Default(method);
            }
        });

        return InterceptProxy.Create<IConnectionMultiplexer>((method, _) =>
            method.Name == "GetDatabase" ? database : InterceptProxy.Default(method));
    }

    // ---- fakes ----

    private sealed class FakeSamlHandler : ISamlHandler
    {
        private readonly SamlAssertionResult? _result;
        public FakeSamlHandler(SamlAssertionResult? result) => _result = result;

        public Task<SamlAssertionResult> ValidateAssertionAsync(string samlResponse, SsoConfiguration config, CancellationToken ct = default)
            => Task.FromResult(_result ?? new SamlAssertionResult(false, null, null, null, new(), "no assertion"));
    }

    private sealed class FakeOidcHandler : IOidcHandler
    {
        public OidcTokenResult Result { get; set; } = new(false, null, null, null, new(), "no token");

        public Task<OidcTokenResult> ExchangeCodeAsync(string code, SsoConfiguration config, CancellationToken ct = default)
            => Task.FromResult(Result);
    }

    private sealed class FakeAuthService : IAuthService
    {
        private readonly PlatformDbContext _db;
        public int ProvisionCount { get; private set; }

        public FakeAuthService(PlatformDbContext db) => _db = db;

        public Task<AppUser> ProvisionSsoUserAsync(string email, string? firstName, string? lastName, Guid organizationId, string defaultRole, CancellationToken ct = default)
        {
            ProvisionCount++;
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = email.ToLowerInvariant(),
                PasswordHash = string.Empty,
                FullName = $"{firstName} {lastName}".Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _db.Users.Add(user);
            _db.SaveChanges();
            return Task.FromResult(user);
        }

        public Task<(AppUser? user, string? error)> RegisterAsync(string email, string password, string fullName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(AppUser? user, string? error)> LoginAsync(string email, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(Organization? org, AppUser? user, string? error)> CreateOrganizationAsync(string orgName, string slug, string email, string password, string fullName, CancellationToken ct = default) => throw new NotSupportedException();
        public string GenerateToken(AppUser user, string? orgId = null, string? orgRole = null) => throw new NotSupportedException();
        public Task<(string token, RefreshToken entity)> GenerateRefreshTokenAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(AppUser? user, string? newAccessToken, string? newRefreshToken, string? error)> RefreshTokenAsync(string refreshToken, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RevokeUserTokensAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<object>> GetUserOrgsAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeGroupMappingRepository : IGroupMappingRepository
    {
        private readonly List<GroupMapping> _mappings;
        public FakeGroupMappingRepository(List<GroupMapping> mappings) => _mappings = mappings;

        public Task<List<GroupMapping>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(_mappings.Where(m => m.OrganizationId == orgId).ToList());

        public Task<List<GroupMapping>> GetByGroupNameAsync(Guid orgId, string idpGroupName, CancellationToken ct = default)
            => Task.FromResult(_mappings.Where(m => m.OrganizationId == orgId && string.Equals(m.IdpGroupName, idpGroupName, StringComparison.OrdinalIgnoreCase)).ToList());

        public Task<GroupMapping> AddAsync(GroupMapping mapping, CancellationToken ct = default)
        {
            _mappings.Add(mapping);
            return Task.FromResult(mapping);
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _mappings.RemoveAll(m => m.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSsoConfigRepository : ISsoConfigurationRepository
    {
        public SsoConfiguration? Config { get; set; }

        public Task<SsoConfiguration?> GetByOrgAsync(Guid orgId, CancellationToken ct = default) => Task.FromResult(Config);
        public Task<SsoConfiguration> UpsertAsync(SsoConfiguration config, CancellationToken ct = default) { Config = config; return Task.FromResult(config); }
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingAuditLogger : IAuditLogger
    {
        public List<AuditEntry> Entries { get; } = new();
        public Task LogAsync(AuditEntry entry, CancellationToken ct = default) { Entries.Add(entry); return Task.CompletedTask; }
        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default) => Task.FromResult(Entries.ToList());
    }
}

using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 11: SSO Auto-Provisioning Correctness
///
/// For any first-time SSO authentication where no matching platform account exists:
///   - if auto-provisioning is ENABLED, a new user SHALL be created with email, first name,
///     and last name from the assertion, assigned to the SSO provider's organization with a
///     default role of "member", using email as the unique identifier;
///   - if auto-provisioning is DISABLED, authentication SHALL be rejected.
///
/// Component under test: SsoService.ProcessSamlCallbackAsync (auto-provisioning logic).
///
/// Validates: Requirements 20.1, 20.2, 20.4, 20.5, 20.6
/// </summary>
public class SsoAutoProvisioningPropertyTests
{
    /// <summary>
    /// 20.1 + 20.2 + 20.4 + 20.5: On a first-time SSO login (no matching account), the outcome is
    /// determined solely by whether auto-provisioning is enabled. When enabled, exactly one user is
    /// created from the assertion attributes (email + first/last name), attached to the SSO
    /// provider's organization with the default "member" role. When disabled, authentication is
    /// rejected and no user is created.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property FirstTimeAuth_ProvisionsWhenEnabled_RejectsWhenDisabled()
    {
        return Prop.ForAll(Arb.From(AssertionGen), assertion =>
        {
            var (autoProvision, email, firstName, lastName) = assertion;

            var orgId = Guid.NewGuid();
            using var db = NewDb();
            db.SsoConfigurations.Add(SamlConfig(orgId, autoProvision));
            db.SaveChanges();

            var service = NewService(db, new StaticSamlHandler(email, firstName, lastName));

            var result = service
                .ProcessSamlCallbackAsync(EncodeSamlResponse())
                .GetAwaiter().GetResult();

            var normalizedEmail = email.ToLowerInvariant();
            var users = db.Users.Where(u => u.Email == normalizedEmail).ToList();

            if (autoProvision)
            {
                // 20.4 (inverse): enabled → authentication succeeds and yields a user.
                if (!result.Success || result.User is null) return false;

                // 20.1: exactly one new user is created, using the assertion email (lowercased,
                // the unique identifier) and the first/last name from the assertion.
                if (users.Count != 1) return false;
                var user = users[0];
                if (user.Email != normalizedEmail) return false;
                var expectedFullName = $"{firstName ?? ""} {lastName ?? ""}".Trim();
                if (user.FullName != expectedFullName) return false;
                if (result.User.Id != user.Id) return false;

                // 20.2 + 20.5: assigned to the SSO provider's organization with default role "member".
                var membership = db.OrganizationMembers.SingleOrDefault(m => m.UserId == user.Id);
                if (membership is null) return false;
                if (membership.OrganizationId != orgId) return false;
                if (membership.Role != "member") return false;

                return true;
            }

            // 20.4: disabled + unknown user → rejected, and nothing is provisioned.
            if (result.Success || result.User is not null) return false;
            if (users.Count != 0) return false;
            if (db.OrganizationMembers.Any()) return false;
            return true;
        });
    }

    /// <summary>
    /// 20.6: The email address is the unique identifier for matching existing accounts. When a user
    /// with the same email (case-insensitively) already exists, SSO login matches that account and
    /// never creates a duplicate — regardless of whether auto-provisioning is enabled.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property ExistingEmail_MatchesAccount_NeverDuplicates()
    {
        var gen =
            from assertion in AssertionGen
            from upperCaseEmail in Gen.Elements(false, true)
            select (assertion, upperCaseEmail);

        return Prop.ForAll(Arb.From(gen), input =>
        {
            var ((autoProvision, email, firstName, lastName), upperCaseEmail) = input;

            var orgId = Guid.NewGuid();
            using var db = NewDb();
            db.SsoConfigurations.Add(SamlConfig(orgId, autoProvision));

            // Seed an existing account. The service stores/compares emails lowercased, matching
            // the platform's normalization, so the existing account uses the lowercased email.
            var existing = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = email.ToLowerInvariant(),
                PasswordHash = "existing-hash",
                FullName = "Existing User",
                IsActive = true,
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                UpdatedAt = DateTime.UtcNow.AddDays(-1),
            };
            db.Users.Add(existing);
            db.SaveChanges();

            // The assertion presents the same email, possibly with different casing.
            var assertedEmail = upperCaseEmail ? email.ToUpperInvariant() : email.ToLowerInvariant();
            var service = NewService(db, new StaticSamlHandler(assertedEmail, firstName, lastName));

            var result = service
                .ProcessSamlCallbackAsync(EncodeSamlResponse())
                .GetAwaiter().GetResult();

            // Matched by email regardless of auto-provisioning setting.
            if (!result.Success || result.User is null) return false;
            if (result.User.Id != existing.Id) return false;

            // No duplicate account was created for that email.
            var users = db.Users.Where(u => u.Email == email.ToLowerInvariant()).ToList();
            if (users.Count != 1) return false;

            return true;
        });
    }

    // ---- Generators ----

    // Emails, first names, and last names drawn from a constrained but representative input space.
    private static readonly Gen<(bool autoProvision, string email, string? firstName, string? lastName)> AssertionGen =
        from autoProvision in Gen.Elements(false, true)
        from local in NonEmptyToken
        from domain in NonEmptyToken
        from firstName in OptionalToken
        from lastName in OptionalToken
        select (autoProvision, $"{local}@{domain}.com", firstName, lastName);

    // 1-10 characters of lowercase letters/digits — a valid, non-empty identifier token.
    private static readonly Gen<string> NonEmptyToken =
        from len in Gen.Choose(1, 10)
        from chars in Gen.ArrayOf(Gen.Elements("abcdefghijklmnopqrstuvwxyz0123456789".ToCharArray()), len)
        select new string(chars);

    // A name that may be absent (null) or a 1-8 letter token, covering the FullName trim behaviour.
    private static readonly Gen<string?> OptionalToken =
        Gen.OneOf(
            Gen.Constant<string?>(null),
            (from len in Gen.Choose(1, 8)
             from chars in Gen.ArrayOf(Gen.Elements("abcdefghijklmnopqrstuvwxyz".ToCharArray()), len)
             select (string?)new string(chars)));

    // ---- Helpers ----

    private static PlatformDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"sso-autoprov-{Guid.NewGuid():N}")
            .Options;
        return new PlatformDbContext(options);
    }

    private static SsoService NewService(PlatformDbContext db, ISamlHandler saml) =>
        new(
            new UnusedConfigRepo(),
            saml,
            new UnusedOidcHandler(),
            new NoOpGroupMappingService(),
            // Auto-provisioning is routed through the real AuthService (the canonical user-creation
            // flow) sharing the same in-memory DbContext, so this property validates the wired path.
            new TerraformValidation.Infrastructure.Auth.AuthService(db, "test-jwt-secret"),
            db,
            null!, // IConnectionMultiplexer is not exercised on the SAML callback path.
            NullLogger<SsoService>.Instance);

    private static SsoConfiguration SamlConfig(Guid orgId, bool autoProvision) => new()
    {
        Id = Guid.NewGuid(),
        OrganizationId = orgId,
        Protocol = "saml",
        Enabled = true,
        AutoProvisioningEnabled = autoProvision,
        DefaultRole = "member",
        SamlEntityId = "platform-entity",
        SamlSsoUrl = "https://idp.example.com/sso",
        SamlCertificate = "cert",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    // ProcessSamlCallbackAsync base64-decodes and XML-parses the payload before delegating to the
    // (stubbed) SAML handler, so it must be a valid base64-encoded XML document.
    private static string EncodeSamlResponse() =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(
            "<samlp:Response xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\" />"));

    // ---- Test doubles ----

    // Returns a fixed, always-valid assertion result so the property can drive the provisioning
    // logic directly with generated attributes.
    private sealed class StaticSamlHandler : ISamlHandler
    {
        private readonly SamlAssertionResult _result;

        public StaticSamlHandler(string email, string? firstName, string? lastName)
            => _result = new SamlAssertionResult(true, email, firstName, lastName, new List<string>(), null);

        public Task<SamlAssertionResult> ValidateAssertionAsync(string samlResponse, SsoConfiguration config, CancellationToken ct = default)
            => Task.FromResult(_result);
    }

    private sealed class NoOpGroupMappingService : IGroupMappingService
    {
        public Task SynchronizeGroupsAsync(Guid userId, Guid orgId, List<string> idpGroups, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<List<GroupMapping>> GetMappingsAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(new List<GroupMapping>());
        public Task<GroupMapping> CreateMappingAsync(Guid orgId, string idpGroupName, Guid teamId, CancellationToken ct = default)
            => Task.FromResult(new GroupMapping());
        public Task DeleteMappingAsync(Guid id, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class UnusedConfigRepo : ISsoConfigurationRepository
    {
        public Task<SsoConfiguration?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<SsoConfiguration> UpsertAsync(SsoConfiguration config, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class UnusedOidcHandler : IOidcHandler
    {
        public Task<OidcTokenResult> ExchangeCodeAsync(string code, SsoConfiguration config, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}

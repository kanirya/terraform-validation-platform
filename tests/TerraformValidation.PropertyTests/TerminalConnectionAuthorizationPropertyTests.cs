using System.Security.Claims;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Api.Realtime;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 6: Terminal Connection Authorization
///
/// For any principal and any (user, workspace) pair, the bridge SHALL accept the connection if and
/// only if the principal satisfies the OperatorOrAdmin policy AND is authorized for the requested
/// workspace; all other connections SHALL be rejected before a session is created.
///
/// Component under test: <see cref="LspBridge.IsAuthorizedForWorkspaceAsync"/> — the workspace-access
/// decision layered on top of the ASP.NET <c>OperatorOrAdmin</c> policy gate. The policy gate itself
/// is enforced by routing (<c>RequireAuthorization("OperatorOrAdmin")</c>) and is not a unit-testable
/// pure function, so this property exercises the workspace decision the handler makes once the policy
/// gate has admitted the request. The same helper backs both the LspBridge and the TerminalBridge.
///
/// The decision layer has three branches:
///   1. an <c>admin</c> role short-circuits to <c>true</c> for any workspace;
///   2. an identified (parseable user id) non-admin user is authorized iff
///      <see cref="WorkspacePermissionResolver.ResolveAsync"/> returns non-null permissions;
///   3. when no user identity is present (the Development loopback bypass that already satisfied the
///      policy gate — an unauthenticated identity, or no identity at all), the workspace check is not
///      applied and the request is admitted. This branch is intentionally permissive and is modeled
///      explicitly below so its behavior is pinned by the property.
///
/// WorkspacePermissionResolver is a concrete class whose <c>ResolveAsync</c> is not virtual, so it is
/// exercised as the real object against an isolated in-memory <see cref="PlatformDbContext"/>: seeding
/// an org-admin membership makes it return non-null (authorized); seeding nothing makes it return null
/// (unauthorized). This drives the null vs non-null decision the bridge depends on.
///
/// Validates: Requirements 4.1, 4.2
/// </summary>
[Trait("Feature", "vscode-grade-editor")]
[Trait("Property", "6: Terminal Connection Authorization")]
public class TerminalConnectionAuthorizationPropertyTests
{
    /// <summary>The shape of the caller's identity as seen by the authorization helper.</summary>
    public enum PrincipalKind
    {
        /// <summary>Authenticated identity carrying a parseable user-id claim — resolver is consulted.</summary>
        AuthenticatedWithUserId,

        /// <summary>Authenticated identity with no parseable user-id claim — TryGetUserId fails while authenticated.</summary>
        AuthenticatedNoUserId,

        /// <summary>An identity that exists but is not authenticated (loopback-style anonymous).</summary>
        Unauthenticated,

        /// <summary>A principal with no identity at all.</summary>
        NoIdentity
    }

    // Non-admin roles used as random "noise" in the principal's role set; none of them should
    // influence the workspace decision (only the "admin" role short-circuits).
    private static readonly string[] NonAdminRoles = { "operator", "viewer", "member", "user" };

    public sealed record Scenario(
        PrincipalKind Kind,
        bool HasAdminRole,
        IReadOnlyList<string> ExtraRoles,
        bool WorkspaceAuthorized);

    // ---- Generators ----

    private static readonly Gen<bool> BoolGen = Gen.Elements(true, false);

    private static Gen<PrincipalKind> KindGen() => Gen.Elements(
        PrincipalKind.AuthenticatedWithUserId,
        PrincipalKind.AuthenticatedNoUserId,
        PrincipalKind.Unauthenticated,
        PrincipalKind.NoIdentity);

    /// <summary>Random subset of the non-admin role pool (independent include/exclude per role).</summary>
    private static Gen<List<string>> ExtraRolesGen()
    {
        var acc = Gen.Constant(new List<string>());
        foreach (var role in NonAdminRoles)
        {
            var current = role;
            acc =
                from list in acc
                from include in BoolGen
                select include ? new List<string>(list) { current } : list;
        }
        return acc;
    }

    private static Gen<Scenario> ScenarioGen() =>
        from kind in KindGen()
        from hasAdmin in BoolGen
        from extraRoles in ExtraRolesGen()
        from wsAuthorized in BoolGen
        select new Scenario(kind, hasAdmin, extraRoles, wsAuthorized);

    public static class ScenarioArb
    {
        public static Arbitrary<Scenario> Scenarios() => Arb.From(ScenarioGen());
    }

    /// <summary>
    /// Builds a <see cref="ClaimsPrincipal"/> matching the scenario's identity shape and role set.
    /// Role claims use <see cref="ClaimTypes.Role"/> (the default role-claim type) so
    /// <see cref="ClaimsPrincipal.IsInRole"/> recognizes them.
    /// </summary>
    private static ClaimsPrincipal BuildPrincipal(Scenario s, Guid userId)
    {
        var claims = new List<Claim>();
        if (s.HasAdminRole)
            claims.Add(new Claim(ClaimTypes.Role, "admin"));
        foreach (var role in s.ExtraRoles)
            claims.Add(new Claim(ClaimTypes.Role, role));

        switch (s.Kind)
        {
            case PrincipalKind.NoIdentity:
                // No identities at all: ClaimsPrincipal.Identity is null.
                return new ClaimsPrincipal();

            case PrincipalKind.Unauthenticated:
                // authenticationType null => IsAuthenticated == false. No user-id claim.
                return new ClaimsPrincipal(new ClaimsIdentity(claims));

            case PrincipalKind.AuthenticatedNoUserId:
                // authenticationType set => IsAuthenticated == true, but no NameIdentifier/sub claim.
                return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));

            case PrincipalKind.AuthenticatedWithUserId:
                claims.Add(new Claim(ClaimTypes.NameIdentifier, userId.ToString()));
                return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));

            default:
                throw new InvalidOperationException($"Unhandled kind {s.Kind}");
        }
    }

    /// <summary>
    /// Independent model of the expected accept/reject decision, derived directly from the three
    /// documented branches (see the class summary) rather than from the implementation.
    /// </summary>
    private static bool ExpectedDecision(Scenario s) => s.Kind switch
    {
        // No identity / unauthenticated => permissive loopback branch (workspace check skipped).
        PrincipalKind.NoIdentity => true,
        PrincipalKind.Unauthenticated => true,
        // Authenticated but no user id: admin role still admits; otherwise rejected.
        PrincipalKind.AuthenticatedNoUserId => s.HasAdminRole,
        // Identified user: admin short-circuit OR resolver-reports-authorized.
        PrincipalKind.AuthenticatedWithUserId => s.HasAdminRole || s.WorkspaceAuthorized,
        _ => false
    };

    [Property(MaxTest = 200, Arbitrary = new[] { typeof(ScenarioArb) })]
    public Property AcceptsIffAdminOrAuthorizedForWorkspace(Scenario scenario)
    {
        var userId = Guid.NewGuid();
        var workspaceId = Guid.NewGuid();
        var orgId = Guid.NewGuid();

        var principal = BuildPrincipal(scenario, userId);

        // Fresh, isolated in-memory database per invocation so seeded state cannot leak across cases.
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"lsp-auth-{Guid.NewGuid()}")
            .Options;
        using var db = new PlatformDbContext(options);

        // Seed a non-null resolver result only when the resolver will actually be consulted
        // (identified non-admin user) and the scenario says the user IS authorized. An org-admin
        // membership makes WorkspacePermissionResolver.ResolveAsync return non-null; seeding nothing
        // leaves it returning null (unauthorized).
        if (scenario is { Kind: PrincipalKind.AuthenticatedWithUserId, HasAdminRole: false, WorkspaceAuthorized: true })
        {
            db.Workspaces.Add(new WorkspaceEntity
            {
                Id = workspaceId,
                OrganizationId = orgId,
                Name = "ws",
                TerraformDirectoryPath = "/tf",
                TfvarsFilePath = "/tf/terraform.tfvars.json",
                EnvironmentName = "dev"
            });
            db.OrganizationMembers.Add(new OrganizationMember
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId,
                Role = "admin",
                JoinedAt = DateTime.UtcNow
            });
            db.SaveChanges();
        }

        var resolver = new WorkspacePermissionResolver(new PermissionService(db), db);

        var actual = LspBridge
            .IsAuthorizedForWorkspaceAsync(principal, workspaceId, resolver, CancellationToken.None)
            .GetAwaiter().GetResult();

        var expected = ExpectedDecision(scenario);

        return (actual == expected).Label(
            $"kind={scenario.Kind} hasAdmin={scenario.HasAdminRole} " +
            $"wsAuthorized={scenario.WorkspaceAuthorized} extraRoles=[{string.Join(",", scenario.ExtraRoles)}] " +
            $"expected={expected} actual={actual}");
    }
}

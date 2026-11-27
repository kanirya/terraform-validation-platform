using Microsoft.EntityFrameworkCore;
using Npgsql;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Migrations;
using Xunit.Abstractions;
using static TerraformValidation.Tests.Integration.RowLevelSecurityHarness;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Cross-tenant access integration test (Requirement 11.3): a worked example, alongside the
/// exhaustive Property 8 (<see cref="RowLevelSecurityCrossTenantReadPropertyTests"/>), that a query
/// carrying <b>no application-level organization filter</b> returns only the current organization's
/// rows purely because of row-level security.
///
/// <para>
/// Where Property 8 sweeps every organization-scoped table with generated scenarios, this test
/// spells out one concrete, readable case against a representative org-scoped table
/// (<c>workspaces</c>): seed rows for two organizations, then run a bare
/// <c>SELECT ... FROM workspaces</c> - no <c>WHERE organization_id = ...</c> clause anywhere - and
/// confirm each session sees only its own organization's rows, while a session with no organization
/// context sees none.
/// </para>
///
/// <para>
/// <b>Why a dedicated database role.</b> The shared fixture connects as the <c>postgres</c>
/// superuser, which bypasses row-level security unconditionally, so every asserted read runs instead
/// as the harness's verified <c>NOSUPERUSER NOBYPASSRLS</c> tenant role. Seeding stays on the
/// superuser connection so the second organization's rows can be planted at all (the policies'
/// <c>WITH CHECK</c> would otherwise refuse them) and so the superuser can read the unfiltered truth
/// as an oracle. The RLS DDL is applied by replaying the <see cref="EnableRowLevelSecurity"/>
/// migration through the shared <see cref="RowLevelSecurityHarness"/>.
/// </para>
///
/// <para>
/// The two organization ids are freshly generated per run, so pre-existing rows left by other tests
/// sharing the container belong to neither organization and cannot perturb the exact row counts.
/// </para>
///
/// <para>
/// Docker is optional locally: when the engine is unreachable the assertions return early with a
/// clear skip message (see <see cref="ContainerAvailability_IsReported"/>) instead of failing.
/// </para>
///
/// Validates: Requirements 11.3
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class CrossTenantAccessIntegrationTests
{
    /// <summary>Representative organization-scoped table the worked example reads from.</summary>
    private const string TargetTable = "workspaces";

    private const int OrgARowCount = 3;
    private const int OrgBRowCount = 2;

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public CrossTenantAccessIntegrationTests(PostgresContainerFixture postgres, ITestOutputHelper output)
    {
        _postgres = postgres;
        _output = output;
    }

    // EF1002: table/column identifiers come from the EF model / catalog (never generated data) and
    // are quoted by Quote(); the organization ids are always passed as parameters. Reading a bare,
    // unfiltered table is the whole point of the test, so a typed LINQ query is not applicable.
#pragma warning disable EF1002, EF1003

    [Fact]
    public async Task UnfilteredRead_ReturnsOnlyTheCurrentOrgsRows_AndNoneWithoutAnOrgContext()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);
            return;
        }

        var harness = await GetHarnessAsync(_postgres);

        // The reads must run as a role that cannot bypass RLS, or the test proves nothing.
        Assert.False(harness.TenantRoleIsSuperuser);
        Assert.False(harness.TenantRoleCanBypassRls);

        var spec = harness.Tables.FirstOrDefault(t => t.Table == TargetTable);
        Assert.True(
            spec is not null,
            $"Expected organization-scoped table '{TargetTable}' to be present and seedable. " +
            $"Seedable tables: {string.Join(", ", harness.Tables.Select(t => t.Table))}. " +
            (harness.UnseedableTables.TryGetValue(TargetTable, out var reason)
                ? $"'{TargetTable}' was excluded because: {reason}"
                : string.Empty));

        // Two distinct organizations, neither of them the "no context" sentinel (Guid.Empty).
        var orgA = Guid.NewGuid();
        var orgB = Guid.NewGuid();

        // --- Seed as the superuser (bypasses RLS, so org B's rows can be planted at all). ---
        await using (var seed = _postgres.CreateDbContext())
        {
            await seed.Database.OpenConnectionAsync();
            try
            {
                // Foreign keys are not what this test is about; 'replica' suppresses FK triggers for
                // this seeding session only. RLS is enforced by the executor and is unaffected by it.
                await seed.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");

                var seededA = await SeedAsync(seed, spec!, orgA, OrgARowCount);
                var seededB = await SeedAsync(seed, spec!, orgB, OrgBRowCount);

                // Non-vacuity: the rows the policy must deny each session really are in the table.
                Assert.Equal(OrgARowCount, seededA);
                Assert.Equal(OrgBRowCount, seededB);
            }
            finally
            {
                await seed.Database.CloseConnectionAsync();
            }
        }

        // --- Read as org A: a bare, unfiltered SELECT returns exactly org A's rows. ---
        await using (var read = harness.CreateTenantContext(orgA))
        {
            var orgsVisibleToA = await SelectAllOrgIdsAsync(read, spec!);

            Assert.Equal(OrgARowCount, orgsVisibleToA.Count);
            Assert.All(orgsVisibleToA, org => Assert.Equal(orgA.ToString(), org));
            Assert.DoesNotContain(orgB.ToString(), orgsVisibleToA);

            _output.WriteLine(
                $"org A session ({orgA}) saw {orgsVisibleToA.Count} unfiltered row(s), all its own; " +
                "org B's rows were invisible.");
        }

        // --- Read as org B: the mirror image - only org B's rows come back. ---
        await using (var read = harness.CreateTenantContext(orgB))
        {
            var orgsVisibleToB = await SelectAllOrgIdsAsync(read, spec!);

            Assert.Equal(OrgBRowCount, orgsVisibleToB.Count);
            Assert.All(orgsVisibleToB, org => Assert.Equal(orgB.ToString(), org));
            Assert.DoesNotContain(orgA.ToString(), orgsVisibleToB);

            _output.WriteLine(
                $"org B session ({orgB}) saw {orgsVisibleToB.Count} unfiltered row(s), all its own; " +
                "org A's rows were invisible.");
        }

        // --- Read with no organization context: no organization-scoped row is returned at all. ---
        await using (var read = harness.CreateTenantContext(organizationId: null))
        {
            var orgScopedRowsWithoutContext = await read.Database
                .SqlQueryRaw<long>(
                    $"SELECT count(*) AS \"Value\" FROM {Quote(spec!.Table)} " +
                    $"WHERE {Quote(spec.OrgColumn)} IS NOT NULL")
                .SingleAsync();

            Assert.Equal(0, orgScopedRowsWithoutContext);

            _output.WriteLine(
                "session with no organization context saw 0 organization-scoped row(s).");
        }
    }

    /// <summary>
    /// Always-running diagnostic recording whether the container-backed assertions above actually
    /// executed, so a green suite is never mistaken for verified cross-tenant isolation.
    /// </summary>
    [Fact]
    public async Task ContainerAvailability_IsReported()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(
                "PostgreSQL container NOT available - cross-tenant access assertions were skipped. " +
                SkipMessage);
            Assert.NotNull(_postgres.SkipReason);
            return;
        }

        var harness = await GetHarnessAsync(_postgres);

        _output.WriteLine(
            "PostgreSQL container available - cross-tenant access assertions executed against a real " +
            $"database as role '{TenantRole}' (superuser={harness.TenantRoleIsSuperuser}, " +
            $"bypassrls={harness.TenantRoleCanBypassRls}).");

        Assert.False(harness.TenantRoleIsSuperuser);
        Assert.False(harness.TenantRoleCanBypassRls);
        Assert.Contains(harness.Tables, t => t.Table == TargetTable);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// A bare, unfiltered read of the organization column - no application-level organization filter
    /// - returned as strings so an unowned (NULL) row surfaces as an empty string rather than being
    /// dropped.
    /// </summary>
    // Rows with a NULL organization are platform-level rows that the policy deliberately shows to
    // every session (see EnableRowLevelSecurity), and other tests sharing the container leave such
    // rows behind. Only organization-owned rows are cross-tenant rows, so only those are counted;
    // counting all rows made this test fail whenever it ran after a test that created such rows.
    private static Task<List<string>> SelectAllOrgIdsAsync(PlatformDbContext db, RlsTableSpec spec) =>
        db.Database
            .SqlQueryRaw<string>(
                $"SELECT {Quote(spec.OrgColumn)}::text AS \"Value\" FROM {Quote(spec.Table)} " +
                $"WHERE {Quote(spec.OrgColumn)} IS NOT NULL")
            .ToListAsync();

    /// <summary>
    /// Inserts <paramref name="rows"/> throwaway rows for one organization and returns how many were
    /// actually stored. A unique-index collision (<c>23505</c>) stops seeding for that organization
    /// rather than failing the test; an RLS refusal (<c>42501</c>) still surfaces loudly.
    /// </summary>
    private static async Task<int> SeedAsync(PlatformDbContext db, RlsTableSpec spec, Guid organizationId, int rows)
    {
        var inserted = 0;

        for (var i = 0; i < rows; i++)
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(spec.BuildInsert(organizationId, NextFiller()));
                inserted++;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                break;
            }
        }

        return inserted;
    }

#pragma warning restore EF1002, EF1003

    private static Task<RlsHarness> GetHarnessAsync(PostgresContainerFixture postgres) =>
        RowLevelSecurityHarness.GetHarnessAsync(postgres);

    private string SkipMessage =>
        SkipMessageFor(
            _postgres,
            "a query with no application-level organization filter returns only the current " +
            "organization's rows.");
}

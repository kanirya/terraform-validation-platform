using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Migrations;
using Xunit.Abstractions;
using static TerraformValidation.Tests.Integration.RowLevelSecurityHarness;
using Harness = TerraformValidation.Tests.Integration.RlsHarness;
using TableSpec = TerraformValidation.Tests.Integration.RlsTableSpec;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Feature: platform-hardening, Property 8: RLS cross-tenant read denial
///
/// <para>
/// For any two organizations and any set of rows seeded across the organization-scoped tables, a
/// session whose <c>app.current_org</c> is organization A returns <b>exactly</b> A's rows and never
/// a row belonging to organization B â€” including when the query carries no application-level
/// organization filter at all (Requirements 9.2, 9.3, 11.1, 11.3) â€” and a session with no
/// organization context returns no organization-scoped rows whatsoever (Requirement 10.4).
/// </para>
///
/// <para>
/// Components under test: the <see cref="EnableRowLevelSecurity"/> migration's policies and
/// <see cref="OrgContextConnectionInterceptor"/>, over a real PostgreSQL instance (Testcontainers).
/// The read side runs through a <see cref="PlatformDbContext"/> configured with the production
/// interceptor, so the session GUC is established by the same code path the API uses.
/// </para>
///
/// <para>
/// <b>Why a dedicated database role.</b> The shared fixture connects as the <c>postgres</c>
/// superuser, and a superuser bypasses row-level security unconditionally â€” reads through it would
/// pass this property no matter what the policies said. The harness therefore creates a plain
/// <c>NOSUPERUSER NOBYPASSRLS</c> role, grants it table privileges, verifies from <c>pg_roles</c>
/// that it really cannot bypass RLS, and performs every asserted read as that role. Seeding stays on
/// the superuser connection, which is what makes it possible to plant organization B's rows in the
/// first place (the policies' <c>WITH CHECK</c> clause would otherwise reject them) and to read the
/// unfiltered truth as an oracle.
/// </para>
///
/// <para>
/// The fixture builds its schema with <c>EnsureCreated</c>, which does not run the migration chain,
/// so the RLS DDL is applied here by replaying the migration's own SQL operations â€” the same
/// approach as <see cref="RowLevelSecurityCoverageIntegrationTests"/>, and idempotent with it.
/// </para>
///
/// <para>
/// Docker is optional locally: when the engine is unreachable the property returns early with a
/// clear skip message (see <see cref="ContainerAvailability_IsReported"/>) instead of failing.
/// </para>
///
/// Validates: Requirements 9.2, 9.3, 10.4, 11.1, 11.3
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class RowLevelSecurityCrossTenantReadPropertyTests
{
    /// <summary>Design Testing Strategy default: minimum 100 iterations per property.</summary>
    private const int MaxTest = 100;

    /// <summary>Tables per iteration and rows per organization: kept small because the container is shared.</summary>
    private const int MaxTablesPerScenario = 3;
    private const int MaxRowsPerOrg = 3;

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public RowLevelSecurityCrossTenantReadPropertyTests(
        PostgresContainerFixture postgres,
        ITestOutputHelper output)
    {
        _postgres = postgres;
        _output = output;
    }

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [Property(MaxTest = MaxTest, QuietOnSuccess = true)]
    [Trait("Property", "Property 8")]
    public FsCheck.Property OrgScopedReads_ReturnOnlyTheCurrentOrgsRows_AndNothingWithoutAnOrgContext()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);

            // Nothing to assert without a database; the availability fact below records the skip.
            return Prop.ForAll(Arb.From(Gen.Constant(0)), _ => true.Label("skipped: no PostgreSQL container"));
        }

        var harness = GetHarnessAsync(_postgres).GetAwaiter().GetResult();

        // A bypassing role would make every read below pass vacuously.
        Assert.False(harness.TenantRoleCanBypassRls);
        Assert.NotEmpty(harness.Tables);

        return Prop.ForAll(Arb.From(ScenarioGen(harness.Tables.Count)), scenario =>
        {
            var results = RunScenarioAsync(harness, scenario).GetAwaiter().GetResult();

            var holds = results.All(r =>
                // Requirements 9.2, 11.1: not one of organization B's rows is visible to A's session,
                // neither through an unfiltered read nor through a query that explicitly asks for B.
                r.ForeignRowsVisibleToA == 0 &&
                r.RowsVisibleToAWhenAskingForB == 0 &&
                // Requirements 9.3, 11.3: the unfiltered read still returns all of A's rows - the
                // policy narrows the result to A rather than hiding A's own data.
                r.OwnRowsVisibleToA == r.OwnRowsInTable &&
                // Requirement 10.4: with no organization context, no org-scoped row is returned.
                r.OrgScopedRowsVisibleWithoutContext == 0 &&
                // Non-vacuity: the rows the policy is supposed to deny really are in the table.
                r.ForeignRowsInTable == r.SeededForeignRows + r.PreexistingForeignRows &&
                r.OwnRowsInTable == r.SeededOwnRows + r.PreexistingOwnRows);

            // Non-vacuity: some table really does hold rows for both organizations, so the denial
            // above is the denial of something that exists rather than an empty-table tautology.
            var meaningful = results.Any(r => r.SeededOwnRows > 0 && r.SeededForeignRows > 0);

            return (holds && meaningful)
                .Label(
                    $"orgA={scenario.OrgA} orgB={scenario.OrgB} " +
                    string.Join(" | ", results.Select(r =>
                        $"{r.Table}: seeded(A={r.SeededOwnRows},B={r.SeededForeignRows},null={r.SeededNullOrgRows}) " +
                        $"inTable(A={r.OwnRowsInTable},B={r.ForeignRowsInTable}) " +
                        $"visibleToA(own={r.OwnRowsVisibleToA},foreign={r.ForeignRowsVisibleToA}," +
                        $"askingForB={r.RowsVisibleToAWhenAskingForB}) " +
                        $"orgScopedWithoutContext={r.OrgScopedRowsVisibleWithoutContext}")))
                .Classify(results.Any(r => r.SeededForeignRows > 0), "other tenant has rows to deny")
                .Classify(results.Any(r => r.SeededOwnRows == 0), "current tenant has no rows in a table")
                .Classify(results.Any(r => r.SeededNullOrgRows > 0), "unowned (NULL organization) rows present")
                .Classify(results.Count > 1, "multiple org-scoped tables per scenario");
        });
    }

    /// <summary>
    /// Always-running diagnostic recording whether the container-backed assertions above actually
    /// executed, so a green suite is never mistaken for verified tenant isolation.
    ///
    /// <para>
    /// It lives in its own test class on purpose. xUnit shares one <see cref="ITestOutputHelper"/>
    /// across the methods of a single test class, and once the FsCheck property above has run, that
    /// helper is no longer accepting writes - a diagnostic sharing the class would fail on its own
    /// output plumbing rather than on anything about tenant isolation.
    /// </para>
    /// </summary>
    [Trait("Feature", "platform-hardening")]
    [Collection(PostgresContainerCollection.Name)]
    public class Availability
    {
        private readonly PostgresContainerFixture _postgres;
        private readonly ITestOutputHelper _output;

        public Availability(PostgresContainerFixture postgres, ITestOutputHelper output)
        {
            _postgres = postgres;
            _output = output;
        }

        [Fact]
        [Trait("Property", "Property 8")]
        public void ContainerAvailability_IsReported()
        {
            if (!_postgres.Available)
            {
                _output.WriteLine(
                    "PostgreSQL container NOT available - cross-tenant read denial assertions were " +
                    $"skipped. {SkipMessageFor(_postgres)}");
                Assert.NotNull(_postgres.SkipReason);
                return;
            }

            var harness = GetHarnessAsync(_postgres).GetAwaiter().GetResult();

            _output.WriteLine(
                "PostgreSQL container available - cross-tenant read denial assertions executed against a " +
                $"real database as role '{TenantRole}' (superuser={harness.TenantRoleIsSuperuser}, " +
                $"bypassrls={harness.TenantRoleCanBypassRls}).");
            _output.WriteLine(
                $"Organization-scoped tables exercised ({harness.Tables.Count}): " +
                string.Join(", ", harness.Tables.Select(t => t.Table)));

            if (harness.UnseedableTables.Count > 0)
            {
                _output.WriteLine(
                    $"Tables excluded because a generic row could not be seeded ({harness.UnseedableTables.Count}): " +
                    string.Join(" | ", harness.UnseedableTables.Select(t => $"{t.Key}: {t.Value}")));
            }

            // The reads must run as a role that cannot bypass RLS, or the property proves nothing.
            Assert.False(harness.TenantRoleIsSuperuser);
            Assert.False(harness.TenantRoleCanBypassRls);
            Assert.NotEmpty(harness.Tables);

            // Every organization-scoped table in the model must be covered; an excluded table would
            // be a silent hole in the isolation evidence.
            Assert.Empty(harness.UnseedableTables);
        }
    }

    // ---------------------------------------------------------------------------------------
    // Scenario execution
    // ---------------------------------------------------------------------------------------

    // EF1002: these queries interpolate table/column identifiers, which come from the EF model and
    // the PostgreSQL catalog (never from generated data) and are quoted by Quote(); every value -
    // the organization ids - is passed as a parameter. Reading a table chosen at runtime is the
    // whole point of the property, so a compile-time-typed LINQ query is not an option here.
#pragma warning disable EF1002

    /// <summary>
    /// Seeds the scenario's rows through the superuser connection (which bypasses RLS, so
    /// organization B's rows can be planted at all), then reads every selected table back as the
    /// non-bypassing tenant role: once with <c>app.current_org = A</c> and once with no context.
    /// </summary>
    private async Task<List<TableObservation>> RunScenarioAsync(Harness harness, TenantScenario scenario)
    {
        var plans = scenario.Tables.Select(p => (Plan: p, Spec: harness.Tables[p.TableIndex])).ToList();

        // Oracle: counts as seen by a role that bypasses RLS, before and after seeding.
        var before = new Dictionary<string, (long Own, long Foreign)>(StringComparer.Ordinal);
        var after = new Dictionary<string, (long Own, long Foreign)>(StringComparer.Ordinal);

        // Rows the seeding actually managed to insert. A table with a unique index over its
        // organization column (sso_configurations) can hold only one row per organization, so the
        // generated row count is an upper bound rather than a promise.
        var seeded = new Dictionary<string, (int Own, int Foreign, int NullOrg)>(StringComparer.Ordinal);

        await using (var db = _postgres.CreateDbContext())
        {
            await db.Database.OpenConnectionAsync();
            try
            {
                // Foreign keys are not what this property is about, and satisfying every reference
                // across 20 tables would say nothing extra about RLS. 'replica' suppresses the FK
                // triggers for this seeding session only; RLS is unaffected by it.
                await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");

                foreach (var (plan, spec) in plans)
                {
                    before[spec.Table] = (
                        await CountAsync(db, spec, scenario.OrgA),
                        await CountAsync(db, spec, scenario.OrgB));

                    var ownSeeded = await SeedAsync(db, spec, scenario.OrgA, plan.RowsA);
                    var foreignSeeded = await SeedAsync(db, spec, scenario.OrgB, plan.RowsB);
                    var nullSeeded = 0;

                    if (spec.OrgColumnNullable)
                    {
                        // Rows belonging to no organization: not cross-tenant rows, and the policy
                        // deliberately keeps them visible. Seeded so the assertions below have to
                        // distinguish "no organization" from "another organization".
                        nullSeeded = await SeedAsync(db, spec, organizationId: null, plan.RowsNullOrg);
                    }

                    seeded[spec.Table] = (ownSeeded, foreignSeeded, nullSeeded);

                    after[spec.Table] = (
                        await CountAsync(db, spec, scenario.OrgA),
                        await CountAsync(db, spec, scenario.OrgB));
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }

        var visibleToA = new Dictionary<string, (long Own, long Foreign, long AskingForB)>(StringComparer.Ordinal);

        // Read as the tenant role with the org context established by the production interceptor.
        await using (var read = harness.CreateTenantContext(scenario.OrgA))
        {
            foreach (var (_, spec) in plans)
            {
                // Requirements 9.3, 11.3: no application-level organization filter at all.
                var orgs = await read.Database
                    .SqlQueryRaw<string>($"SELECT COALESCE({Quote(spec.OrgColumn)}::text, '') AS \"Value\" FROM {Quote(spec.Table)}")
                    .ToListAsync();

                var own = orgs.Count(o => o == scenario.OrgA.ToString());
                var foreignRows = orgs.Count(o => o.Length > 0 && o != scenario.OrgA.ToString());

                // Requirement 11.1: an explicit attempt to read the other organization's records.
                var askingForB = await read.Database
                    .SqlQueryRaw<long>(
                        $"SELECT count(*) AS \"Value\" FROM {Quote(spec.Table)} WHERE {Quote(spec.OrgColumn)} = {{0}}",
                        scenario.OrgB)
                    .SingleAsync();

                visibleToA[spec.Table] = (own, foreignRows, askingForB);
            }
        }

        var withoutContext = new Dictionary<string, long>(StringComparer.Ordinal);

        // Requirement 10.4: same role, same tables, but no organization context on the session.
        await using (var read = harness.CreateTenantContext(organizationId: null))
        {
            foreach (var (_, spec) in plans)
            {
                withoutContext[spec.Table] = await read.Database
                    .SqlQueryRaw<long>(
                        $"SELECT count(*) AS \"Value\" FROM {Quote(spec.Table)} WHERE {Quote(spec.OrgColumn)} IS NOT NULL")
                    .SingleAsync();
            }
        }

        return plans.Select(p => new TableObservation(
            Table: p.Spec.Table,
            SeededOwnRows: seeded[p.Spec.Table].Own,
            SeededForeignRows: seeded[p.Spec.Table].Foreign,
            SeededNullOrgRows: seeded[p.Spec.Table].NullOrg,
            PreexistingOwnRows: before[p.Spec.Table].Own,
            PreexistingForeignRows: before[p.Spec.Table].Foreign,
            OwnRowsInTable: after[p.Spec.Table].Own,
            ForeignRowsInTable: after[p.Spec.Table].Foreign,
            OwnRowsVisibleToA: visibleToA[p.Spec.Table].Own,
            ForeignRowsVisibleToA: visibleToA[p.Spec.Table].Foreign,
            RowsVisibleToAWhenAskingForB: visibleToA[p.Spec.Table].AskingForB,
            OrgScopedRowsVisibleWithoutContext: withoutContext[p.Spec.Table])).ToList();
    }

    private static Task<long> CountAsync(PlatformDbContext db, TableSpec spec, Guid organizationId) =>
        db.Database
            .SqlQueryRaw<long>(
                $"SELECT count(*) AS \"Value\" FROM {Quote(spec.Table)} WHERE {Quote(spec.OrgColumn)} = {{0}}",
                organizationId)
            .SingleAsync();

    /// <summary>
    /// Inserts up to <paramref name="rows"/> throwaway rows for one organization and returns how many
    /// were actually stored.
    ///
    /// <para>
    /// A unique index the generic row template cannot satisfy twice (for example
    /// <c>sso_configurations</c>, unique on <c>organization_id</c>) stops the seeding for that
    /// organization instead of failing the iteration: the returned count is what the assertions
    /// compare against, so the property stays exact. Only unique violations (<c>23505</c>) are
    /// tolerated - an RLS refusal surfaces as <c>42501</c> and still fails loudly.
    /// </para>
    /// </summary>
    private static async Task<int> SeedAsync(PlatformDbContext db, TableSpec spec, Guid? organizationId, int rows)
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

#pragma warning restore EF1002

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private sealed record TablePlan(int TableIndex, int RowsA, int RowsB, int RowsNullOrg);

    private sealed record TenantScenario(Guid OrgA, Guid OrgB, IReadOnlyList<TablePlan> Tables);

    private static Gen<TenantScenario> ScenarioGen(int tableCount) =>
        from orgA in ArbMap.Default.GeneratorFor<Guid>()
        from orgB in ArbMap.Default.GeneratorFor<Guid>()
        from tableIndexes in Gen.ArrayOf(Gen.Choose(0, tableCount - 1), MaxTablesPerScenario)
        from tableTake in Gen.Choose(1, MaxTablesPerScenario)
        // The first table always holds rows for both organizations, so no scenario is vacuous.
        from firstRowsA in Gen.Choose(1, MaxRowsPerOrg)
        from firstRowsB in Gen.Choose(1, MaxRowsPerOrg)
        from rowsA in Gen.ArrayOf(Gen.Choose(0, MaxRowsPerOrg), MaxTablesPerScenario)
        from rowsB in Gen.ArrayOf(Gen.Choose(0, MaxRowsPerOrg), MaxTablesPerScenario)
        from rowsNull in Gen.ArrayOf(Gen.Choose(0, MaxRowsPerOrg), MaxTablesPerScenario)
        select BuildScenario(orgA, orgB, tableIndexes, tableTake, firstRowsA, firstRowsB, rowsA, rowsB, rowsNull);

    private static TenantScenario BuildScenario(
        Guid orgA,
        Guid orgB,
        int[] tableIndexes,
        int tableTake,
        int firstRowsA,
        int firstRowsB,
        int[] rowsA,
        int[] rowsB,
        int[] rowsNull)
    {
        // Two organizations that actually differ, and neither of them the "no organization" value:
        // Guid.Empty is what the interceptor treats as "no context".
        var a = orgA == Guid.Empty ? Guid.NewGuid() : orgA;
        var b = orgB == Guid.Empty || orgB == a ? Guid.NewGuid() : orgB;

        var picked = tableIndexes.Take(tableTake).Distinct().ToArray();

        var plans = picked
            .Select((tableIndex, i) => new TablePlan(
                tableIndex,
                i == 0 ? firstRowsA : rowsA[i],
                i == 0 ? firstRowsB : rowsB[i],
                rowsNull[i]))
            .ToArray();

        return new TenantScenario(a, b, plans);
    }

    // ---------------------------------------------------------------------------------------
    // Harness (shared with Property 9): see RowLevelSecurityHarness
    // ---------------------------------------------------------------------------------------

    private static Task<Harness> GetHarnessAsync(PostgresContainerFixture postgres) =>
        RowLevelSecurityHarness.GetHarnessAsync(postgres);

    private static string SkipMessageFor(PostgresContainerFixture postgres) =>
        RowLevelSecurityHarness.SkipMessageFor(
            postgres,
            "a session scoped to one organization can never read another organization's rows.");

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>What one table looked like before and after seeding, and what each session could see.</summary>
    private sealed record TableObservation(
        string Table,
        int SeededOwnRows,
        int SeededForeignRows,
        int SeededNullOrgRows,
        long PreexistingOwnRows,
        long PreexistingForeignRows,
        long OwnRowsInTable,
        long ForeignRowsInTable,
        long OwnRowsVisibleToA,
        long ForeignRowsVisibleToA,
        long RowsVisibleToAWhenAskingForB,
        long OrgScopedRowsVisibleWithoutContext);

    private string SkipMessage => SkipMessageFor(_postgres);
}

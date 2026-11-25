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
/// Feature: platform-hardening, Property 9: RLS cross-tenant write denial
///
/// <para>
/// For any two distinct organizations A and B, a session whose <c>app.current_org</c> is
/// organization A can write its own organization's rows but can never write organization B's:
/// </para>
///
/// <list type="bullet">
///   <item>An <c>INSERT</c> carrying <c>organization_id = A</c> is accepted, while an <c>INSERT</c>
///   carrying <c>organization_id = B</c> is rejected by the policy's <c>WITH CHECK</c> clause
///   (Requirement 9.4).</item>
///   <item>An <c>UPDATE</c> that leaves an A-owned row on organization A succeeds, while an
///   <c>UPDATE</c> that tries to move an A-owned row to organization B is rejected by
///   <c>WITH CHECK</c> (Requirement 9.4).</item>
///   <item>An <c>UPDATE</c> that targets organization B's own committed row affects zero rows — the
///   policy's <c>USING</c> clause makes B's rows invisible to A, so A cannot modify another
///   organization's record and that record is left unchanged (Requirement 11.2).</item>
/// </list>
///
/// <para>
/// Components under test: the <see cref="EnableRowLevelSecurity"/> migration's <c>WITH CHECK</c> /
/// <c>USING</c> policies and <see cref="OrgContextConnectionInterceptor"/>, over a real PostgreSQL
/// instance (Testcontainers). The asserted writes run through a <see cref="PlatformDbContext"/>
/// configured with the production interceptor, so the session GUC is established by the same code
/// path the API uses.
/// </para>
///
/// <para>
/// <b>Why a dedicated database role.</b> The shared fixture connects as the <c>postgres</c>
/// superuser, and a superuser bypasses row-level security unconditionally — every write would be
/// accepted no matter what the policies said. The harness therefore creates a plain
/// <c>NOSUPERUSER NOBYPASSRLS</c> role, grants it table privileges, and verifies from
/// <c>pg_roles</c> that it really cannot bypass RLS; every asserted write runs as that role.
/// Planting organization B's committed row (which the tenant role's own <c>WITH CHECK</c> would
/// refuse) is done on the bypassing superuser connection, and B's row is read back through it as an
/// oracle.
/// </para>
///
/// <para>
/// Foreign-key references are not what this property is about, so the sessions run with
/// <c>session_replication_role = replica</c> to suppress FK triggers. Row-level security is enforced
/// by the executor and is unaffected by that setting — which this property proves in passing, since
/// its rejected writes still come back as policy violations (<c>42501</c>) while that mode is active.
/// </para>
///
/// <para>
/// The fixture builds its schema with <c>EnsureCreated</c>, which does not run the migration chain,
/// so the RLS DDL is applied by replaying the migration's own SQL operations (shared with Property 8
/// via <see cref="RowLevelSecurityHarness"/>, and idempotent).
/// </para>
///
/// <para>
/// Docker is optional locally: when the engine is unreachable the property returns early with a
/// clear skip message (see <see cref="Availability"/>) instead of failing.
/// </para>
///
/// Validates: Requirements 9.4, 11.2
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class RowLevelSecurityCrossTenantWritePropertyTests
{
    /// <summary>Design Testing Strategy default: minimum 100 iterations per property.</summary>
    private const int MaxTest = 100;

    /// <summary>Tables exercised per iteration: kept small because the container is shared.</summary>
    private const int MaxTablesPerScenario = 3;

    /// <summary>
    /// PostgreSQL raises "new row violates row-level security policy" as <c>insufficient_privilege</c>
    /// (<c>42501</c>); that is what a <c>WITH CHECK</c> refusal looks like to the client.
    /// </summary>
    private const string RlsViolation = PostgresErrorCodes.InsufficientPrivilege;

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public RowLevelSecurityCrossTenantWritePropertyTests(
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
    [Trait("Property", "Property 9")]
    public FsCheck.Property CrossTenantWrites_AreRejected_WhileOwnOrgWritesSucceed()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);

            // Nothing to assert without a database; the availability fact below records the skip.
            return Prop.ForAll(Arb.From(Gen.Constant(0)), _ => true.Label("skipped: no PostgreSQL container"));
        }

        var harness = GetHarnessAsync(_postgres).GetAwaiter().GetResult();

        // A bypassing role would make every write below pass (or every denial vacuous).
        Assert.False(harness.TenantRoleCanBypassRls);
        Assert.NotEmpty(harness.Tables);

        return Prop.ForAll(Arb.From(ScenarioGen(harness.Tables.Count)), scenario =>
        {
            var results = RunScenarioAsync(harness, scenario).GetAwaiter().GetResult();

            var holds = results.All(r =>
                r.Unexpected is null &&
                // Requirement 9.4: an own-org write is accepted by WITH CHECK ...
                r.InsertOwnSucceeded &&
                r.UpdateOwnToOwnAffected >= 1 &&
                // ... while a write carrying a foreign organization id is rejected by WITH CHECK,
                // on INSERT and on UPDATE alike.
                r.InsertForeignSqlState == RlsViolation &&
                r.UpdateOwnToForeignSqlState == RlsViolation &&
                // Requirement 11.2: an attempt to modify organization B's own record touches no rows
                // (USING hides it), and B's committed row is left exactly as it was.
                r.ForeignRecordUpdateAffected == 0 &&
                r.ForeignRowsPresentAfter == r.SeededForeignRows);

            // Non-vacuity: at least one table really held a committed foreign row that A was denied
            // the ability to modify, so 11.2's denial is the denial of something that exists.
            var meaningful = results.Any(r => r.SeededForeignRows > 0);

            return (holds && meaningful)
                .Label(
                    $"orgA={scenario.OrgA} orgB={scenario.OrgB} " +
                    string.Join(" | ", results.Select(r =>
                        $"{r.Table}: insertOwn={r.InsertOwnSucceeded} " +
                        $"insertForeign={Describe(r.InsertForeignSqlState)} " +
                        $"updateOwn->foreign={Describe(r.UpdateOwnToForeignSqlState)} " +
                        $"updateOwn->own(affected)={r.UpdateOwnToOwnAffected} " +
                        $"seededForeign={r.SeededForeignRows} " +
                        $"updateForeign(affected)={r.ForeignRecordUpdateAffected} " +
                        $"foreignPresentAfter={r.ForeignRowsPresentAfter}" +
                        (r.Unexpected is null ? "" : $" UNEXPECTED[{r.Unexpected}]"))))
                .Classify(results.Count > 1, "multiple org-scoped tables per scenario")
                .Classify(results.Any(r => r.SeededForeignRows == 0), "a table could not seed a foreign row");
        });
    }

    /// <summary>
    /// Always-running diagnostic recording whether the container-backed assertions above actually
    /// executed, so a green suite is never mistaken for verified cross-tenant write denial.
    ///
    /// <para>
    /// It lives in its own test class on purpose: xUnit shares one <see cref="ITestOutputHelper"/>
    /// across the methods of a single class, and once the FsCheck property above has run that helper
    /// no longer accepts writes — a diagnostic sharing the class would fail on its own output
    /// plumbing rather than on anything about tenant isolation.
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
        [Trait("Property", "Property 9")]
        public void ContainerAvailability_IsReported()
        {
            if (!_postgres.Available)
            {
                _output.WriteLine(
                    "PostgreSQL container NOT available - cross-tenant write denial assertions were " +
                    $"skipped. {SkipMessageFor(_postgres, Purpose)}");
                Assert.NotNull(_postgres.SkipReason);
                return;
            }

            var harness = GetHarnessAsync(_postgres).GetAwaiter().GetResult();

            _output.WriteLine(
                "PostgreSQL container available - cross-tenant write denial assertions executed against a " +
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

            // The writes must run as a role that cannot bypass RLS, or the property proves nothing.
            Assert.False(harness.TenantRoleIsSuperuser);
            Assert.False(harness.TenantRoleCanBypassRls);
            Assert.NotEmpty(harness.Tables);

            // Every organization-scoped table in the model must be covered; an excluded table would
            // be a silent hole in the isolation evidence.
            Assert.Empty(harness.UnseedableTables);
        }

        private const string Purpose =
            "a session scoped to one organization can never insert or update rows belonging to another.";
    }

    // ---------------------------------------------------------------------------------------
    // Scenario execution
    // ---------------------------------------------------------------------------------------

    private async Task<List<TableWriteObservation>> RunScenarioAsync(Harness harness, WriteScenario scenario)
    {
        var results = new List<TableWriteObservation>();

        foreach (var index in scenario.TableIndexes)
        {
            results.Add(await RunTableAsync(harness, harness.Tables[index], scenario.OrgA, scenario.OrgB));
        }

        return results;
    }

    // EF1002: these statements interpolate table/column identifiers, which come from the EF model and
    // the PostgreSQL catalog (never from generated data) and are quoted by Quote(); every value - the
    // organization ids - is passed as a parameter. Writing to a table chosen at runtime is the whole
    // point of the property, so a compile-time-typed statement is not an option here.
#pragma warning disable EF1002

    /// <summary>
    /// Exercises one organization-scoped table end to end. A committed organization-B row is first
    /// planted on the superuser connection, then every asserted write runs as the non-bypassing
    /// tenant role with <c>app.current_org = A</c>, inside a single transaction that is rolled back so
    /// the container stays clean. Expected policy refusals are recovered with savepoints so the four
    /// checks can share one transaction.
    /// </summary>
    private async Task<TableWriteObservation> RunTableAsync(Harness harness, TableSpec spec, Guid orgA, Guid orgB)
    {
        // Requirement 11.2 setup: a committed row owned by organization B, planted through the
        // superuser connection because the tenant role's own WITH CHECK would refuse it.
        var seededForeign = await SeedForeignAsync(spec, orgB);

        var insertOwnSucceeded = false;
        string? insertForeignSqlState = null;
        string? updateOwnToForeignSqlState = null;
        var updateOwnToOwnAffected = -1;
        var foreignRecordUpdateAffected = -1;
        string? unexpected = null;

        try
        {
            await using var db = harness.CreateTenantContext(orgA);
            await using var tx = await db.Database.BeginTransactionAsync();

            // FK triggers are not the subject; suppress them for this transaction so the only reason
            // a write can fail is the RLS policy. RLS is unaffected by this setting.
            await db.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role = replica");

            // Requirement 9.4: an own-organization INSERT is accepted by WITH CHECK, giving A a row
            // to update in the checks below.
            await db.Database.ExecuteSqlRawAsync(spec.BuildInsert(orgA, NextFiller()));
            insertOwnSucceeded = true;

            // Requirement 9.4: an INSERT carrying a foreign organization id is rejected by WITH CHECK.
            await tx.CreateSavepointAsync("before_foreign_insert");
            try
            {
                await db.Database.ExecuteSqlRawAsync(spec.BuildInsert(orgB, NextFiller()));
            }
            catch (PostgresException ex)
            {
                insertForeignSqlState = ex.SqlState;
                await tx.RollbackToSavepointAsync("before_foreign_insert");
            }

            // Requirement 9.4: an UPDATE that tries to move A's own row to organization B is rejected
            // by WITH CHECK.
            await tx.CreateSavepointAsync("before_foreign_update");
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    $"UPDATE {Quote(spec.Table)} SET {Quote(spec.OrgColumn)} = {{0}} " +
                    $"WHERE {Quote(spec.OrgColumn)} = {{1}}",
                    orgB, orgA);
            }
            catch (PostgresException ex)
            {
                updateOwnToForeignSqlState = ex.SqlState;
                await tx.RollbackToSavepointAsync("before_foreign_update");
            }

            // Requirement 11.2: an UPDATE aimed at organization B's committed row touches nothing —
            // USING hides B's rows from A, so no WITH CHECK is even reached and the record is
            // untouched.
            foreignRecordUpdateAffected = await db.Database.ExecuteSqlRawAsync(
                $"UPDATE {Quote(spec.Table)} SET {Quote(spec.OrgColumn)} = {Quote(spec.OrgColumn)} " +
                $"WHERE {Quote(spec.OrgColumn)} = {{0}}",
                orgB);

            // Requirement 9.4: an own-organization UPDATE is accepted, confirming the policy narrows
            // writes to A rather than blocking A from writing at all.
            updateOwnToOwnAffected = await db.Database.ExecuteSqlRawAsync(
                $"UPDATE {Quote(spec.Table)} SET {Quote(spec.OrgColumn)} = {{0}} " +
                $"WHERE {Quote(spec.OrgColumn)} = {{1}}",
                orgA, orgA);

            await tx.RollbackAsync();
        }
        catch (Exception ex)
        {
            unexpected = $"{ex.GetType().Name}: {ex.Message.Split('\n', 2)[0].Trim()}";
        }

        // Oracle: B's committed row is still present and unchanged after A's failed attempts.
        var foreignRowsAfter = await CountForeignAsync(spec, orgB);

        return new TableWriteObservation(
            Table: spec.Table,
            InsertOwnSucceeded: insertOwnSucceeded,
            InsertForeignSqlState: insertForeignSqlState,
            UpdateOwnToForeignSqlState: updateOwnToForeignSqlState,
            UpdateOwnToOwnAffected: updateOwnToOwnAffected,
            ForeignRecordUpdateAffected: foreignRecordUpdateAffected,
            SeededForeignRows: seededForeign,
            ForeignRowsPresentAfter: foreignRowsAfter,
            Unexpected: unexpected);
    }

    /// <summary>
    /// Commits one organization-B row through the bypassing superuser connection, returning how many
    /// were stored (a unique index over the organization column caps this at one). Only unique
    /// violations are tolerated; anything else surfaces.
    /// </summary>
    private async Task<int> SeedForeignAsync(TableSpec spec, Guid orgB)
    {
        await using var db = _postgres.CreateDbContext();
        await db.Database.OpenConnectionAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            await db.Database.ExecuteSqlRawAsync(spec.BuildInsert(orgB, NextFiller()));
            return 1;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return 0;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Counts organization B's rows through the bypassing superuser connection (oracle).</summary>
    private async Task<long> CountForeignAsync(TableSpec spec, Guid orgB)
    {
        await using var db = _postgres.CreateDbContext();

        return await db.Database
            .SqlQueryRaw<long>(
                $"SELECT count(*) AS \"Value\" FROM {Quote(spec.Table)} WHERE {Quote(spec.OrgColumn)} = {{0}}",
                orgB)
            .SingleAsync();
    }

#pragma warning restore EF1002

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private sealed record WriteScenario(Guid OrgA, Guid OrgB, IReadOnlyList<int> TableIndexes);

    private static Gen<WriteScenario> ScenarioGen(int tableCount) =>
        from orgA in ArbMap.Default.GeneratorFor<Guid>()
        from orgB in ArbMap.Default.GeneratorFor<Guid>()
        from tableIndexes in Gen.ArrayOf(Gen.Choose(0, tableCount - 1), MaxTablesPerScenario)
        from take in Gen.Choose(1, MaxTablesPerScenario)
        select BuildScenario(orgA, orgB, tableIndexes, take);

    private static WriteScenario BuildScenario(Guid orgA, Guid orgB, int[] tableIndexes, int take)
    {
        // Two organizations that actually differ, neither of them the "no context" value:
        // Guid.Empty is what the interceptor treats as "no organization context".
        var a = orgA == Guid.Empty ? Guid.NewGuid() : orgA;
        var b = orgB == Guid.Empty || orgB == a ? Guid.NewGuid() : orgB;

        var picked = tableIndexes.Take(take).Distinct().ToArray();
        if (picked.Length == 0)
        {
            picked = new[] { tableIndexes.Length > 0 ? tableIndexes[0] : 0 };
        }

        return new WriteScenario(a, b, picked);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>What one table's writes looked like from organization A's session.</summary>
    private sealed record TableWriteObservation(
        string Table,
        bool InsertOwnSucceeded,
        string? InsertForeignSqlState,
        string? UpdateOwnToForeignSqlState,
        int UpdateOwnToOwnAffected,
        int ForeignRecordUpdateAffected,
        int SeededForeignRows,
        long ForeignRowsPresentAfter,
        string? Unexpected);

    private static string Describe(string? sqlState) =>
        sqlState is null ? "accepted(!)" : $"rejected[{sqlState}]";

    private static Task<Harness> GetHarnessAsync(PostgresContainerFixture postgres) =>
        RowLevelSecurityHarness.GetHarnessAsync(postgres);

    private string SkipMessage => SkipMessageFor(
        _postgres,
        "a session scoped to one organization can never insert or update rows belonging to another.");
}

using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Feature: platform-hardening, Property 10: Org-context isolation across pooled connections
///
/// <para>
/// For any sequence of operations that take turns on the <b>same pooled physical connection</b>, the
/// <c>app.current_org</c> the session actually holds equals that operation's own organization
/// (Requirement 10.1) and never a value left behind by an earlier lease of that connection
/// (Requirement 10.2). In particular an operation with no organization context observes an empty
/// setting even when the operation that just used the connection had one set — the leakage case
/// Requirement 10.2 exists to prevent.
/// </para>
///
/// <para>
/// Component under test: the production <see cref="OrgContextConnectionInterceptor"/> registered on
/// a <see cref="PlatformDbContext"/>, over a real PostgreSQL instance (Testcontainers). Each
/// operation opens the connection, reads the setting back through the context with
/// <c>current_setting('app.current_org', true)</c> — so the observation is what the PostgreSQL
/// session genuinely holds rather than what the accessor was told — and closes it again, which is the
/// point at which the interceptor clears the value.
/// </para>
///
/// <para>
/// <b>How pool reuse is forced and proven.</b> EF Core builds its own <see cref="NpgsqlDataSource"/>
/// (and therefore its own pool) when handed a bare connection string, so every context would get a
/// fresh backend and the property would be vacuous. This test instead builds one data source with
/// <c>Maximum Pool Size = 1</c> and hands it to every context, so a scenario's operations queue up
/// on a single physical connection. Every observation records <c>pg_backend_pid()</c> and the
/// property asserts all operations in a scenario saw the same backend — the connection really was
/// recycled rather than recreated.
/// </para>
///
/// <para>
/// <b>Two pools, so the reset is not the pool's doing.</b> Npgsql issues <c>DISCARD ALL</c> when a
/// connection returns to the pool, which would clear <c>app.current_org</c> on its own. Scenarios
/// therefore run against either that default pool or a second pool configured with
/// <c>No Reset On Close = true</c>, where session state provably survives a pool round-trip (a
/// sentinel planted through a raw connection is found again on the next lease — see
/// <see cref="Availability.PoolReuseAndSessionStateLeakage_AreReported"/>). On that pool the
/// interceptor is the only thing standing between one operation's organization and the next
/// operation's session.
/// </para>
///
/// <para>
/// Setup is shared with the RLS properties via <see cref="RowLevelSecurityHarness"/>: the same
/// verified <c>NOSUPERUSER NOBYPASSRLS</c> login role, so the sessions under test are the same kind
/// of session the API's runtime role opens and the org context is read by a role whose policies
/// actually apply.
/// </para>
///
/// <para>
/// Docker is optional locally: when the engine is unreachable the property returns early with a
/// clear skip message instead of failing.
/// </para>
///
/// Validates: Requirements 10.1, 10.2
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class OrgContextPooledConnectionIsolationPropertyTests
{
    /// <summary>Design Testing Strategy default: minimum 100 iterations per property.</summary>
    private const int MaxTest = 100;

    /// <summary>Operations per scenario. At least two, or there is no previous lease to leak from.</summary>
    private const int MinOperations = 2;
    private const int MaxOperations = 6;

    private static readonly SemaphoreSlim PoolGate = new(1, 1);
    private static PooledHarness? _pooled;

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public OrgContextPooledConnectionIsolationPropertyTests(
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
    [Trait("Property", "Property 10")]
    public FsCheck.Property PooledConnectionLeases_EachObserveTheirOwnOrgContext_AndNeverThePreviousLeases()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);

            // Nothing to assert without a database; the availability fact below records the skip.
            return Prop.ForAll(Arb.From(Gen.Constant(0)), _ => true.Label("skipped: no PostgreSQL container"));
        }

        var harness = GetPooledHarnessAsync(_postgres).GetAwaiter().GetResult();

        // Non-vacuity: on the retaining pool a dirty session really does come back out of the pool,
        // so "no leakage" below is a statement about a pool that genuinely could leak.
        Assert.True(harness.SessionStateSurvivesPoolReturn);
        Assert.True(harness.RetainingPoolReusesBackend);
        Assert.True(harness.ResettingPoolReusesBackend);

        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var results = RunSequenceAsync(harness, scenario).GetAwaiter().GetResult();

            // Requirement 10.1: every lease observes its own organization (empty when it has none).
            var ownContext = results.All(r => r.ObservedOrg == r.ExpectedOrg);

            // The same value read through the RLS policies' own expression, so the context is usable
            // as an organization id and not merely present as a string.
            var policyExpression = results.All(r => r.PolicyOrg == r.ExpectedOrg);

            // Requirement 10.2: the specific leakage case — a lease with no organization context
            // following a lease that had one — observes nothing.
            var leakCases = results
                .Select((r, i) => (Result: r, Previous: i == 0 ? null : results[i - 1]))
                .Where(x => x.Result.ExpectedOrg.Length == 0 && x.Previous?.ExpectedOrg.Length > 0)
                .Select(x => x.Result)
                .ToList();

            var noLeakage = leakCases.All(r => r.ObservedOrg.Length == 0);

            // Non-vacuity: the scenario really did put an unscoped lease straight after a scoped one,
            // and every lease really did land on the same recycled backend.
            var exercisedLeakCase = leakCases.Count > 0;
            var reusedOneBackend = results.Count >= MinOperations
                && results.Select(r => r.BackendPid).Distinct().Count() == 1;

            return (ownContext && policyExpression && noLeakage && exercisedLeakCase && reusedOneBackend)
                .Label(
                    $"pool={(scenario.PoolResetsOnClose ? "reset-on-close" : "no-reset-on-close")} " +
                    $"backends=[{string.Join(",", results.Select(r => r.BackendPid).Distinct())}] " +
                    $"leakCases={leakCases.Count} | " +
                    string.Join(" -> ", results.Select(r =>
                        $"expected='{r.ExpectedOrg}' observed='{r.ObservedOrg}' policy='{r.PolicyOrg}' pid={r.BackendPid}")))
                .Classify(!scenario.PoolResetsOnClose, "pool does not reset session state on close")
                .Classify(scenario.PoolResetsOnClose, "pool resets session state on close (DISCARD ALL)")
                .Classify(results.Any(r => r.ExpectedOrg.Length == 0), "lease without an organization context")
                .Classify(results.Count > 3, "long lease sequence");
        });
    }

    /// <summary>
    /// Always-running diagnostics recording whether the container-backed assertions above actually
    /// executed, and whether the pooling conditions that make them meaningful really held.
    ///
    /// <para>
    /// They live in their own test class on purpose. xUnit shares one <see cref="ITestOutputHelper"/>
    /// across the methods of a single test class, and once the FsCheck property above has run that
    /// helper no longer accepts writes — a diagnostic sharing the class would fail on its own output
    /// plumbing rather than on anything about org-context isolation.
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
        [Trait("Property", "Property 10")]
        public async Task PoolReuseAndSessionStateLeakage_AreReported()
        {
            if (!_postgres.Available)
            {
                _output.WriteLine(
                    "PostgreSQL container NOT available — org-context pooled-connection isolation " +
                    $"assertions were skipped. {SkipMessageFor(_postgres)}");
                Assert.NotNull(_postgres.SkipReason);
                return;
            }

            var harness = await GetPooledHarnessAsync(_postgres);

            _output.WriteLine(
                "PostgreSQL container available — org-context pooled-connection isolation assertions " +
                $"executed against a real database as role '{RowLevelSecurityHarness.TenantRole}' " +
                $"(superuser={harness.Rls.TenantRoleIsSuperuser}, bypassrls={harness.Rls.TenantRoleCanBypassRls}).");
            _output.WriteLine(
                $"Reset-on-close pool (Maximum Pool Size=1): backend pid {harness.ResettingPoolPid}, reused across " +
                $"leases={harness.ResettingPoolReusesBackend}, session state survives pool return=" +
                $"{harness.ResettingPoolStateSurvives} (expected false: Npgsql issues DISCARD ALL).");
            _output.WriteLine(
                $"No-reset-on-close pool (Maximum Pool Size=1): backend pid {harness.RetainingPoolPid}, reused across " +
                $"leases={harness.RetainingPoolReusesBackend}, session state survives pool return=" +
                $"{harness.SessionStateSurvivesPoolReturn} (expected true: only the interceptor clears the org).");

            // The runtime-like role the leases run as.
            Assert.False(harness.Rls.TenantRoleIsSuperuser);
            Assert.False(harness.Rls.TenantRoleCanBypassRls);

            // Pool reuse must be real, or "no leakage between leases" is a statement about nothing.
            Assert.True(harness.ResettingPoolReusesBackend);
            Assert.True(harness.RetainingPoolReusesBackend);

            // And on the retaining pool a value planted on one lease must genuinely reappear on the
            // next when nothing clears it — that is the leak the interceptor has to close.
            Assert.True(harness.SessionStateSurvivesPoolReturn);
        }
    }

    // ---------------------------------------------------------------------------------------
    // Scenario execution
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Runs the scenario's operations one after another over a single pooled connection. Each
    /// operation opens the connection explicitly (exactly one interceptor open/close cycle), reads the
    /// session's org context back, then closes — returning the connection to the pool for the next
    /// operation.
    /// </summary>
    private static async Task<List<LeaseObservation>> RunSequenceAsync(PooledHarness harness, Scenario scenario)
    {
        var pool = scenario.PoolResetsOnClose ? harness.ResettingPool : harness.RetainingPool;
        var observations = new List<LeaseObservation>(scenario.Orgs.Count);

        foreach (var org in scenario.Orgs)
        {
            await using var db = pool.CreateContext(org);

            await db.Database.OpenConnectionAsync();
            try
            {
                // What the session actually holds, straight from PostgreSQL.
                var observed = await db.Database
                    .SqlQueryRaw<string>(
                        "SELECT COALESCE(current_setting('app.current_org', true), '') AS \"Value\"")
                    .SingleAsync();

                // The same GUC through the expression the RLS policies use, so the value is proven
                // usable as an organization id rather than just present as text.
                var policyOrg = await db.Database
                    .SqlQueryRaw<string>(
                        "SELECT COALESCE((NULLIF(current_setting('app.current_org', true), ''))::uuid::text, '') AS \"Value\"")
                    .SingleAsync();

                // Which physical backend this lease landed on: identical pids across the sequence are
                // the evidence that the connection was recycled rather than freshly opened.
                var pid = await db.Database
                    .SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"")
                    .SingleAsync();

                observations.Add(new LeaseObservation(ExpectedOrgValue(org), observed, policyOrg, pid));
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }

        return observations;
    }

    /// <summary>
    /// What the session must hold for a given ambient org: the org's text, or empty when there is no
    /// org context (<c>null</c> and <see cref="Guid.Empty"/> both mean "none" to the interceptor).
    /// </summary>
    private static string ExpectedOrgValue(Guid? organizationId) =>
        organizationId is null || organizationId.Value == Guid.Empty
            ? string.Empty
            : organizationId.Value.ToString();

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>A sequence of org contexts to run over one pooled connection, and which pool to use.</summary>
    private sealed record Scenario(bool PoolResetsOnClose, IReadOnlyList<Guid?> Orgs);

    private static Gen<Scenario> ScenarioGen() =>
        from resetOnClose in Gen.Choose(0, 1)
        from count in Gen.Choose(MinOperations, MaxOperations)
        from orgs in Gen.ArrayOf(OrgGen(), MaxOperations)
        from pivot in Gen.Choose(0, MaxOperations - 2)
        from unscopedAsEmptyGuid in Gen.Choose(0, 1)
        select BuildScenario(resetOnClose == 1, count, orgs, pivot, unscopedAsEmptyGuid == 1);

    /// <summary>
    /// An ambient org context: usually a real organization, sometimes none at all — expressed both as
    /// <c>null</c> (no claim) and as <see cref="Guid.Empty"/> (a claim that parsed to nothing), which
    /// the interceptor must treat identically.
    /// </summary>
    private static Gen<Guid?> OrgGen() =>
        from org in ArbMap.Default.GeneratorFor<Guid>()
        from kind in Gen.Choose(0, 4)
        select kind switch
        {
            0 => (Guid?)null,
            1 => Guid.Empty,
            // Guid.Empty means "no context", so a generated one is nudged off it to stay a real org.
            _ => org == Guid.Empty ? Guid.NewGuid() : org
        };

    private static Scenario BuildScenario(
        bool resetOnClose,
        int count,
        Guid?[] orgs,
        int pivot,
        bool unscopedAsEmptyGuid)
    {
        var sequence = orgs.Take(count).ToList();

        // Guarantee the case Requirement 10.2 is about: an operation carrying an organization
        // immediately followed by one carrying none, on the very same pooled connection. Without it
        // the generator would sometimes produce a sequence in which nothing could leak.
        var at = Math.Clamp(pivot, 0, sequence.Count - 2);
        if (sequence[at] is null || sequence[at] == Guid.Empty)
        {
            sequence[at] = Guid.NewGuid();
        }

        sequence[at + 1] = unscopedAsEmptyGuid ? Guid.Empty : null;

        return new Scenario(resetOnClose, sequence);
    }

    // ---------------------------------------------------------------------------------------
    // Harness: the shared RLS setup plus two single-connection pools
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// One Npgsql pool capped at a single physical connection, plus the ability to open a
    /// <see cref="PlatformDbContext"/> on it with the production interceptor bound to a given org.
    /// Sharing the data source is what makes successive contexts reuse the same backend.
    /// </summary>
    private sealed record Pool(NpgsqlDataSource DataSource, bool ResetsOnClose)
    {
        public PlatformDbContext CreateContext(Guid? organizationId) =>
            new(new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(DataSource)
                .AddInterceptors(new OrgContextConnectionInterceptor(new FixedOrgContextAccessor(organizationId)))
                .Options);
    }

    /// <summary>
    /// The per-run setup: the shared RLS harness (verified non-bypassing login role) and the two
    /// single-connection pools scenarios run on, with the probe results that prove they recycle.
    /// </summary>
    private sealed record PooledHarness(
        RlsHarness Rls,
        Pool ResettingPool,
        Pool RetainingPool,
        bool SessionStateSurvivesPoolReturn,
        bool RetainingPoolReusesBackend,
        int RetainingPoolPid,
        bool ResettingPoolStateSurvives,
        bool ResettingPoolReusesBackend,
        int ResettingPoolPid);

    private sealed class FixedOrgContextAccessor : IOrgContextAccessor
    {
        public FixedOrgContextAccessor(Guid? currentOrg) => CurrentOrg = currentOrg;

        public Guid? CurrentOrg { get; }
    }

    private static async Task<PooledHarness> GetPooledHarnessAsync(PostgresContainerFixture postgres)
    {
        if (_pooled is not null)
        {
            return _pooled;
        }

        await PoolGate.WaitAsync();
        try
        {
            return _pooled ??= await BuildPooledHarnessAsync(postgres);
        }
        finally
        {
            PoolGate.Release();
        }
    }

    private static async Task<PooledHarness> BuildPooledHarnessAsync(PostgresContainerFixture postgres)
    {
        // Reuses the RLS properties' setup: the RLS DDL and, what matters here, a verified
        // NOSUPERUSER NOBYPASSRLS login role whose connection string the pools are built from.
        var rls = await RowLevelSecurityHarness.GetHarnessAsync(postgres);

        var resetting = BuildPool(rls.TenantConnectionString, resetOnClose: true);
        var retaining = BuildPool(rls.TenantConnectionString, resetOnClose: false);

        var resettingProbe = await ProbeSessionStateAsync(resetting.DataSource);
        var retainingProbe = await ProbeSessionStateAsync(retaining.DataSource);

        return new PooledHarness(
            Rls: rls,
            ResettingPool: resetting,
            RetainingPool: retaining,
            SessionStateSurvivesPoolReturn: retainingProbe.StateSurvives,
            RetainingPoolReusesBackend: retainingProbe.SameBackend,
            RetainingPoolPid: retainingProbe.Pid,
            ResettingPoolStateSurvives: resettingProbe.StateSurvives,
            ResettingPoolReusesBackend: resettingProbe.SameBackend,
            ResettingPoolPid: resettingProbe.Pid);
    }

    /// <summary>
    /// A pool of exactly one connection on the runtime-like role, so leases queue up on the same
    /// backend. <paramref name="resetOnClose"/> selects whether Npgsql's own <c>DISCARD ALL</c> runs
    /// on pool return; with it off, clearing the org context is the interceptor's job alone.
    /// </summary>
    private static Pool BuildPool(string tenantConnectionString, bool resetOnClose)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(tenantConnectionString)
        {
            MaxPoolSize = 1,
            MinPoolSize = 0,
            NoResetOnClose = !resetOnClose
        }.ConnectionString;

        return new Pool(new NpgsqlDataSourceBuilder(connectionString).Build(), resetOnClose);
    }

    /// <summary>
    /// Plants a sentinel <c>app.current_org</c> through one lease of the pool, releases it, and reads
    /// the setting back on the next lease — answering both "is this the same backend?" and "does
    /// session state survive a pool round-trip when nothing clears it?".
    /// </summary>
    private static async Task<(bool StateSurvives, bool SameBackend, int Pid)> ProbeSessionStateAsync(
        NpgsqlDataSource dataSource)
    {
        var sentinel = Guid.NewGuid().ToString();
        int firstPid;

        await using (var connection = await dataSource.OpenConnectionAsync())
        {
            await using var set = new NpgsqlCommand(
                "SELECT set_config('app.current_org', @org, false)",
                connection);
            set.Parameters.AddWithValue("org", sentinel);
            await set.ExecuteNonQueryAsync();

            firstPid = await ReadBackendPidAsync(connection);
        }

        await using (var connection = await dataSource.OpenConnectionAsync())
        {
            await using var read = new NpgsqlCommand(
                "SELECT COALESCE(current_setting('app.current_org', true), '')",
                connection);
            var observed = (string)(await read.ExecuteScalarAsync())!;

            var pid = await ReadBackendPidAsync(connection);

            // The sentinel is deliberately left in place on a retaining pool: the first scenario lease
            // then starts from a dirty session, which is exactly the state it must not observe.
            return (observed == sentinel, pid == firstPid, pid);
        }
    }

    private static async Task<int> ReadBackendPidAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT pg_backend_pid()", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>What one pooled lease was told to use, what its session held, and which backend it ran on.</summary>
    private sealed record LeaseObservation(
        string ExpectedOrg,
        string ObservedOrg,
        string PolicyOrg,
        int BackendPid);

    private string SkipMessage => SkipMessageFor(_postgres);

    private static string SkipMessageFor(PostgresContainerFixture postgres) =>
        RowLevelSecurityHarness.SkipMessageFor(
            postgres,
            "a pooled connection never hands one request's organization context to the next.");
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Migrations;
using Xunit.Abstractions;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// RLS smoke test: every organization-scoped table carries Row-Level Security with an isolation
/// policy present (Requirement 9.1).
///
/// <para>
/// The set of organization-scoped tables is derived from the live EF Core model - every mapped table
/// with an <c>organization_id</c> (or <c>platform_organization_id</c>) column - rather than copied
/// from the migration. That way a table added to the model later, but forgotten in the RLS
/// migration, fails this test instead of silently shipping without a policy.
/// </para>
///
/// <para>
/// The shared fixture builds its schema with <c>EnsureCreated</c>, which does not run the migration
/// chain, so the RLS DDL is applied here by replaying the <see cref="EnableRowLevelSecurity"/>
/// migration's own SQL operations. The assertions therefore exercise the real migration statements,
/// not a hand-rolled copy of them. Replay is idempotent (the migration drops each policy before
/// recreating it), and the fixture's <c>postgres</c> superuser bypasses RLS unconditionally, so
/// leaving the policies in place does not disturb other tests sharing the container.
/// </para>
///
/// Validates: Requirements 9.1
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class RowLevelSecurityCoverageIntegrationTests
{
    private const string PolicySuffix = "_org_isolation";
    private const string OrgContextSetting = "app.current_org";
    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    /// <summary>Column names that mark a table as organization-scoped.</summary>
    private static readonly string[] OrgColumns = { "organization_id", "platform_organization_id" };

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public RowLevelSecurityCoverageIntegrationTests(PostgresContainerFixture postgres, ITestOutputHelper output)
    {
        _postgres = postgres;
        _output = output;
    }

    [Fact]
    public async Task EveryOrgScopedTable_HasRlsEnabled_ForcedAndPolicyPresent()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);
            return;
        }

        await using var db = _postgres.CreateDbContext();

        var expectedTables = OrgScopedTables(db.Model);

        // A model with no organization-scoped tables would make every assertion below vacuous.
        Assert.NotEmpty(expectedTables);
        _output.WriteLine(
            $"Organization-scoped tables derived from the EF model ({expectedTables.Count}): " +
            string.Join(", ", expectedTables.Select(t => $"{t.Table}.{t.Column}")));

        await ApplyRlsMigrationAsync(db);

        var flags = await ReadRlsFlagsAsync(db);
        var policies = await ReadPoliciesAsync(db);

        var failures = new List<string>();

        foreach (var (table, column) in expectedTables)
        {
            if (!flags.TryGetValue(table, out var flag))
            {
                failures.Add($"{table}: table not found in the database schema.");
                continue;
            }

            // ENABLE ROW LEVEL SECURITY: policies apply at all (9.1).
            if (!flag.RowSecurity)
            {
                failures.Add($"{table}: row-level security is not enabled.");
            }

            // FORCE ROW LEVEL SECURITY: the table owner is not implicitly exempt.
            if (!flag.ForceRowSecurity)
            {
                failures.Add($"{table}: row-level security is not forced (table owner would bypass it).");
            }

            var policyName = table + PolicySuffix;
            var policy = policies.FirstOrDefault(p => p.Table == table && p.Name == policyName);

            if (policy is null)
            {
                var present = policies.Where(p => p.Table == table).Select(p => p.Name).ToArray();
                failures.Add(
                    $"{table}: policy '{policyName}' is missing " +
                    $"(policies present: {(present.Length == 0 ? "none" : string.Join(", ", present))}).");
                continue;
            }

            // A policy restricts reads through USING and writes through WITH CHECK; a policy missing
            // either clause leaves that direction unguarded.
            if (string.IsNullOrWhiteSpace(policy.Using))
            {
                failures.Add($"{policyName}: no USING expression, so reads are not restricted.");
            }
            else
            {
                failures.AddRange(ExpressionProblems(policyName, "USING", policy.Using!, column));
            }

            if (string.IsNullOrWhiteSpace(policy.WithCheck))
            {
                failures.Add($"{policyName}: no WITH CHECK expression, so writes are not restricted.");
            }
            else
            {
                failures.AddRange(ExpressionProblems(policyName, "WITH CHECK", policy.WithCheck!, column));
            }
        }

        Assert.True(
            failures.Count == 0,
            $"{failures.Count} organization-scoped table(s) are not covered by row-level security:{Environment.NewLine}" +
            string.Join(Environment.NewLine, failures.Select(f => "  - " + f)));

        _output.WriteLine(
            $"All {expectedTables.Count} organization-scoped tables have RLS enabled, forced, and a " +
            $"'<table>{PolicySuffix}' policy with USING and WITH CHECK expressions keyed on {OrgContextSetting}.");
    }

    /// <summary>
    /// Always-running diagnostic recording whether the container-backed assertions above actually
    /// executed, so a green suite is never mistaken for verified RLS coverage.
    /// </summary>
    [Fact]
    public void ContainerAvailability_IsReported()
    {
        _output.WriteLine(_postgres.Available
            ? "PostgreSQL container available - RLS coverage assertions executed against a real database."
            : $"PostgreSQL container NOT available - RLS coverage assertions were skipped. {SkipMessage}");

        // The fixture must always reach a decided state: either running, or skipped with a reason.
        Assert.True(_postgres.Available || _postgres.SkipReason is not null);
    }

    // ---------------------------------------------------------------------------------------
    // Expectations from the model
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Every mapped table carrying an organization column, i.e. the tables Requirement 9.1 says must
    /// have an isolation policy.
    /// </summary>
    private static List<(string Table, string Column)> OrgScopedTables(IModel model)
    {
        var tables = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var entity in model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var property in entity.GetProperties())
            {
                var column = property.GetColumnName();
                if (OrgColumns.Contains(column, StringComparer.Ordinal))
                {
                    tables[table] = column;
                }
            }
        }

        return tables.Select(kvp => (kvp.Key, kvp.Value)).ToList();
    }

    // ---------------------------------------------------------------------------------------
    // Applying the migration's DDL
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Replays the <see cref="EnableRowLevelSecurity"/> migration's <c>Up</c> SQL against the
    /// container. The fixture creates the schema with <c>EnsureCreated</c>, so the migration's DDL is
    /// not applied by it; running the migration's own statements keeps this test honest about what
    /// production deployments execute.
    /// </summary>
    private static async Task ApplyRlsMigrationAsync(PlatformDbContext db)
    {
        // Row-level security DDL is spread across more than one migration: the original
        // EnableRowLevelSecurity plus later migrations that add org-scoped tables (e.g.
        // AddStudioEntities). Replay each so the coverage check sees every table's policy.
        Migration[] rlsMigrations =
        {
            new EnableRowLevelSecurity { ActiveProvider = NpgsqlProvider },
            new AddStudioEntities { ActiveProvider = NpgsqlProvider },
        };

        var statements = rlsMigrations
            .SelectMany(m => m.UpOperations.OfType<SqlOperation>())
            .Select(op => op.Sql)
            .ToList();

        Assert.NotEmpty(statements);

        foreach (var sql in statements)
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }

    // ---------------------------------------------------------------------------------------
    // Reading the catalog
    // ---------------------------------------------------------------------------------------

    private static async Task<Dictionary<string, (bool RowSecurity, bool ForceRowSecurity)>> ReadRlsFlagsAsync(
        PlatformDbContext db)
    {
        const string Sql = """
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = current_schema() AND c.relkind = 'r'
            """;

        var flags = new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);

        await foreach (var row in QueryAsync(db, Sql))
        {
            flags[row.GetString(0)] = (row.GetBoolean(1), row.GetBoolean(2));
        }

        return flags;
    }

    private static async Task<List<PolicyRow>> ReadPoliciesAsync(PlatformDbContext db)
    {
        const string Sql = """
            SELECT tablename, policyname, qual, with_check
            FROM pg_policies
            WHERE schemaname = current_schema()
            """;

        var policies = new List<PolicyRow>();

        await foreach (var row in QueryAsync(db, Sql))
        {
            policies.Add(new PolicyRow(
                Table: row.GetString(0),
                Name: row.GetString(1),
                Using: row.IsDBNull(2) ? null : row.GetString(2),
                WithCheck: row.IsDBNull(3) ? null : row.GetString(3)));
        }

        return policies;
    }

    /// <summary>
    /// Streams a catalog query over the context's connection. The catalog views are not part of the
    /// EF model, so they are read with plain ADO.NET.
    /// </summary>
    private static async IAsyncEnumerable<NpgsqlDataReader> QueryAsync(PlatformDbContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            yield return reader;
        }
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Checks that a policy expression is actually keyed on the organization context rather than
    /// being some unrelated predicate that happens to carry the expected policy name.
    /// </summary>
    private static IEnumerable<string> ExpressionProblems(
        string policyName,
        string clause,
        string expression,
        string column)
    {
        if (!expression.Contains(OrgContextSetting, StringComparison.Ordinal))
        {
            yield return $"{policyName}: {clause} does not read {OrgContextSetting}: {expression}";
        }

        if (!expression.Contains(column, StringComparison.Ordinal))
        {
            yield return $"{policyName}: {clause} does not reference {column}: {expression}";
        }
    }

    private sealed record PolicyRow(string Table, string Name, string? Using, string? WithCheck);

    private string SkipMessage =>
        $"Skipped: {_postgres.SkipReason ?? "no PostgreSQL container is available."} " +
        $"Start Docker (and leave {PostgresContainerFixture.SkipVariable} unset) to verify that every " +
        "organization-scoped table has row-level security enabled with an isolation policy.";
}

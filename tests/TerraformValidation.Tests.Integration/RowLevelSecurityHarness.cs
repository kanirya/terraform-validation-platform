using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Migrations;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Shared setup for the row-level-security properties (Property 8 cross-tenant reads, Property 9
/// cross-tenant writes): the RLS DDL applied to the fixture's database, a verified non-bypassing
/// login role to act as, and a generic insert template for every organization-scoped table.
///
/// <para>
/// <b>Why a dedicated database role.</b> The shared fixture connects as the <c>postgres</c>
/// superuser, and a superuser bypasses row-level security unconditionally — every assertion would
/// pass no matter what the policies said. The harness therefore creates a plain
/// <c>NOSUPERUSER NOBYPASSRLS</c> role, grants it table privileges, and verifies from
/// <c>pg_roles</c> that it really cannot bypass RLS. The superuser connection stays available for
/// seeding (planting another organization's rows, which the policies' <c>WITH CHECK</c> would
/// otherwise refuse) and for reading the unfiltered truth as an oracle.
/// </para>
///
/// <para>
/// The fixture builds its schema with <c>EnsureCreated</c>, which does not run the migration chain,
/// so the RLS DDL is applied here by replaying the <see cref="EnableRowLevelSecurity"/> migration's
/// own SQL operations — the same approach as <see cref="RowLevelSecurityCoverageIntegrationTests"/>,
/// and idempotent with it.
/// </para>
///
/// <para>
/// The build runs once per test run behind a gate and is shared by every property that needs it, so
/// the container is set up at most once even though the properties live in separate classes.
/// </para>
/// </summary>
internal static class RowLevelSecurityHarness
{
    /// <summary>Non-superuser, non-bypass role every asserted statement runs as.</summary>
    public const string TenantRole = "rls_tenant_reader";

    private const string TenantPassword = "rls_tenant_reader_pw";

    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    /// <summary>Column names that mark a table as organization-scoped.</summary>
    private static readonly string[] OrgColumns = { "organization_id", "platform_organization_id" };

    private static readonly SemaphoreSlim HarnessGate = new(1, 1);
    private static RlsHarness? _harness;

    /// <summary>Makes generated filler values unique across the whole run (unique indexes, slugs, ...).</summary>
    private static int _fillerCounter;

    public static async Task<RlsHarness> GetHarnessAsync(PostgresContainerFixture postgres)
    {
        if (_harness is not null)
        {
            return _harness;
        }

        await HarnessGate.WaitAsync();
        try
        {
            return _harness ??= await BuildHarnessAsync(postgres);
        }
        finally
        {
            HarnessGate.Release();
        }
    }

    public static int NextFiller() => Interlocked.Increment(ref _fillerCounter);

    /// <summary>Quotes an identifier taken from the EF model / catalog, never from generated data.</summary>
    public static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    public static string SkipMessageFor(PostgresContainerFixture postgres, string purpose) =>
        $"Skipped: {postgres.SkipReason ?? "no PostgreSQL container is available."} " +
        $"Start Docker (and leave {PostgresContainerFixture.SkipVariable} unset) to verify that {purpose}";

    private static async Task<RlsHarness> BuildHarnessAsync(PostgresContainerFixture postgres)
    {
        await using var db = postgres.CreateDbContext();

        await ApplyRlsMigrationAsync(db);
        await CreateTenantRoleAsync(db);

        var (isSuperuser, canBypass) = await ReadRoleAttributesAsync(db);

        var tenantConnectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Username = TenantRole,
            Password = TenantPassword
        }.ConnectionString;

        var specs = new List<RlsTableSpec>();
        var unseedable = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (table, column) in OrgScopedTables(db.Model))
        {
            var (nullable, required) = await ReadColumnsAsync(db, table, column);
            var spec = new RlsTableSpec(table, column, nullable, required);

            // A template that cannot produce a row would silently drop the table from a property,
            // so each one is probed once here (and rolled back) rather than failing mid-iteration.
            var failure = await ProbeInsertAsync(db, spec);
            if (failure is null)
            {
                specs.Add(spec);
            }
            else
            {
                unseedable[table] = failure;
            }
        }

        return new RlsHarness(tenantConnectionString, isSuperuser, canBypass, specs, unseedable);
    }

    /// <summary>
    /// Replays the <see cref="EnableRowLevelSecurity"/> migration's <c>Up</c> SQL, because the fixture
    /// creates its schema with <c>EnsureCreated</c> and therefore never runs the migration chain.
    /// Idempotent: the migration drops each policy before recreating it.
    /// </summary>
    private static async Task ApplyRlsMigrationAsync(PlatformDbContext db)
    {
        // RLS DDL lives in more than one migration: EnableRowLevelSecurity plus later migrations
        // that introduce org-scoped tables (e.g. AddStudioEntities). Replay each migration's Sql
        // operations so every org-scoped table is covered.
        Migration[] rlsMigrations =
        {
            new EnableRowLevelSecurity { ActiveProvider = NpgsqlProvider },
            new AddStudioEntities { ActiveProvider = NpgsqlProvider },
        };

        foreach (var sql in rlsMigrations.SelectMany(m => m.UpOperations.OfType<SqlOperation>()).Select(op => op.Sql))
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }

    /// <summary>
    /// Creates the login role the asserted statements use. It is deliberately a plain role: no
    /// superuser, no <c>BYPASSRLS</c>, and no table ownership, which is the only configuration under
    /// which the policies actually apply.
    ///
    /// <para>
    /// It is also granted <c>SET</c> on <c>session_replication_role</c> (PostgreSQL 15+ parameter
    /// privileges). Foreign keys are not what the RLS properties are about, and satisfying every
    /// reference across 20 tables would say nothing extra about tenant isolation, so the write
    /// property suppresses FK triggers for its own session. RLS is enforced by the executor and is
    /// unaffected by <c>session_replication_role</c> — which the write property proves in passing,
    /// since its rejected inserts still come back as policy violations while that mode is active.
    /// </para>
    /// </summary>
    private static async Task CreateTenantRoleAsync(PlatformDbContext db)
    {
        await db.Database.ExecuteSqlRawAsync($@"
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{TenantRole}') THEN
        ALTER ROLE {TenantRole} LOGIN PASSWORD '{TenantPassword}' NOSUPERUSER NOBYPASSRLS;
    ELSE
        CREATE ROLE {TenantRole} LOGIN PASSWORD '{TenantPassword}'
            NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE INHERIT;
    END IF;
END
$$;");

        await db.Database.ExecuteSqlRawAsync($@"
GRANT USAGE ON SCHEMA public TO {TenantRole};
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {TenantRole};
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {TenantRole};
GRANT SET ON PARAMETER session_replication_role TO {TenantRole};");
    }

    private static async Task<(bool IsSuperuser, bool CanBypassRls)> ReadRoleAttributesAsync(PlatformDbContext db)
    {
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = @role",
            connection);
        command.Parameters.AddWithValue("role", TenantRole);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            throw new InvalidOperationException($"Role '{TenantRole}' was not created.");
        }

        return (reader.GetBoolean(0), reader.GetBoolean(1));
    }

    /// <summary>
    /// Every mapped table carrying an organization column, derived from the live EF model so a table
    /// added later is exercised automatically rather than being quietly untested.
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

    /// <summary>
    /// Reads whether the organization column is nullable and which other columns an insert must
    /// supply (NOT NULL, no default, not identity/generated).
    /// </summary>
    private static async Task<(bool OrgNullable, List<RlsColumnSpec> Required)> ReadColumnsAsync(
        PlatformDbContext db,
        string table,
        string orgColumn)
    {
        const string Sql = """
            SELECT column_name, udt_name, character_maximum_length, is_nullable,
                   column_default, is_identity, is_generated
            FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = @table
            ORDER BY ordinal_position
            """;

        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(Sql, connection);
        command.Parameters.AddWithValue("table", table);

        var required = new List<RlsColumnSpec>();
        var orgNullable = true;

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var name = reader.GetString(0);
            var udt = reader.GetString(1);
            var maxLength = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
            var nullable = reader.GetString(3) == "YES";
            var hasDefault = !reader.IsDBNull(4);
            var isIdentity = reader.GetString(5) == "YES";
            var isGenerated = reader.GetString(6) != "NEVER";

            if (name == orgColumn)
            {
                orgNullable = nullable;
                continue;
            }

            if (!nullable && !hasDefault && !isIdentity && !isGenerated)
            {
                required.Add(new RlsColumnSpec(name, udt, maxLength));
            }
        }

        return (orgNullable, required);
    }

    /// <summary>
    /// Inserts one throwaway row and rolls it back, returning the failure message when the table
    /// cannot be seeded generically.
    /// </summary>
#pragma warning disable EF1002 // Identifiers come from the EF model / catalog and are quoted.
    private static async Task<string?> ProbeInsertAsync(PlatformDbContext db, RlsTableSpec spec)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            await db.Database.ExecuteSqlRawAsync(spec.BuildInsert(Guid.NewGuid(), NextFiller()));
            return null;
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message.Split('\n', 2)[0].Trim()}";
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }
#pragma warning restore EF1002
}

/// <summary>
/// The per-run setup shared by every iteration: the RLS DDL applied, a verified non-bypassing role
/// to act as, and an insert template per organization-scoped table.
/// </summary>
internal sealed record RlsHarness(
    string TenantConnectionString,
    bool TenantRoleIsSuperuser,
    bool TenantRoleCanBypassRls,
    IReadOnlyList<RlsTableSpec> Tables,
    IReadOnlyDictionary<string, string> UnseedableTables)
{
    /// <summary>
    /// A context on the tenant role whose session GUC is set by the production
    /// <see cref="OrgContextConnectionInterceptor"/> — <c>null</c> meaning "no org context".
    /// </summary>
    public PlatformDbContext CreateTenantContext(Guid? organizationId) =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(TenantConnectionString)
            .AddInterceptors(new OrgContextConnectionInterceptor(new FixedOrgContextAccessor(organizationId)))
            .Options);

    private sealed class FixedOrgContextAccessor : IOrgContextAccessor
    {
        public FixedOrgContextAccessor(Guid? currentOrg) => CurrentOrg = currentOrg;

        public Guid? CurrentOrg { get; }
    }
}

/// <summary>
/// One organization-scoped table plus enough column metadata to insert a throwaway row into it.
/// </summary>
internal sealed record RlsTableSpec(
    string Table,
    string OrgColumn,
    bool OrgColumnNullable,
    IReadOnlyList<RlsColumnSpec> RequiredColumns)
{
    /// <summary>
    /// An <c>INSERT</c> naming every column the table requires: filler values for the mandatory
    /// columns, and <paramref name="organizationId"/> (or NULL) for the organization column.
    /// </summary>
    public string BuildInsert(Guid? organizationId, int filler)
    {
        var columns = RequiredColumns
            .Select(c => RowLevelSecurityHarness.Quote(c.Name))
            .Append(RowLevelSecurityHarness.Quote(OrgColumn));

        var values = RequiredColumns
            .Select(c => c.Literal(filler))
            .Append(organizationId is { } org ? $"'{org}'::uuid" : "NULL");

        return
            $"INSERT INTO {RowLevelSecurityHarness.Quote(Table)} ({string.Join(", ", columns)}) " +
            $"VALUES ({string.Join(", ", values)})";
    }
}

/// <summary>A column that must be supplied on insert (NOT NULL, no default, not generated).</summary>
internal sealed record RlsColumnSpec(string Name, string UdtName, int? MaxLength)
{
    /// <summary>
    /// A syntactically valid, type-appropriate throwaway value. Text values embed
    /// <paramref name="filler"/> so rows stay distinct under unique indexes.
    /// </summary>
    /// <remarks>
    /// No literal may contain a brace: EF Core treats <c>{...}</c> in raw SQL as a parameter
    /// placeholder, so <c>'{}'::jsonb</c> would be rejected before it ever reached PostgreSQL.
    /// Empty JSON and empty arrays are therefore written with constructors instead.
    /// Numeric and temporal values vary with <paramref name="filler"/> so a unique index spanning
    /// them is satisfied row after row.
    /// </remarks>
    public string Literal(int filler) => UdtName switch
    {
        "uuid" => $"'{Guid.NewGuid()}'::uuid",
        "bool" => "false",
        // int2 tops out at 32767, so the filler is folded into range before use.
        "int2" => (filler % 30000).ToString(),
        "int4" or "int8" => filler.ToString(),
        "numeric" or "float4" or "float8" => filler.ToString(),
        "timestamp" or "timestamptz" => $"(now() + interval '1 microsecond' * {filler})",
        "date" => $"(current_date + {filler % 3000})",
        "time" or "timetz" => $"('00:00:00'::{UdtName} + interval '1 microsecond' * {filler})",
        "interval" => $"(interval '1 microsecond' * {filler})",
        "json" => "json_build_object()",
        "jsonb" => "jsonb_build_object()",
        "bytea" => @"'\x'::bytea",
        "inet" or "cidr" => $"'127.0.0.1'::{UdtName}",
        var array when array.StartsWith('_') => $"ARRAY[]::{array[1..]}[]",
        _ => TextLiteral(filler)
    };

    /// <summary>
    /// Filler text, trimmed from the left when the column is short so the unique suffix survives.
    /// </summary>
    private string TextLiteral(int filler)
    {
        var value = $"rls-{filler}";
        if (MaxLength is { } max && value.Length > max)
        {
            value = max <= 0 ? string.Empty : value[^max..];
        }

        return $"'{value.Replace("'", "''")}'";
    }
}

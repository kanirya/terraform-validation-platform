using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TerraformValidation.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Enables PostgreSQL Row-Level Security on every organization-scoped table and installs an
    /// isolation policy keyed on the <c>app.current_org</c> session GUC that
    /// <c>OrgContextConnectionInterceptor</c> sets per request (Requirements 9.1-9.4).
    ///
    /// RLS is defense-in-depth: application query filters stay in place, and the database enforces a
    /// second boundary so a query that forgets its organization filter still cannot read another
    /// tenant's rows.
    ///
    /// Each table gets <c>ENABLE ROW LEVEL SECURITY</c> plus <c>FORCE ROW LEVEL SECURITY</c> so the
    /// table owner is not implicitly exempt, and a single policy whose <c>USING</c> clause governs
    /// reads (9.2, 9.3) while its <c>WITH CHECK</c> clause rejects writes carrying a foreign
    /// organization id (9.4). When <c>app.current_org</c> is unset or empty, <c>NULLIF</c> yields
    /// NULL, the predicate is never true, and no organization-scoped rows are visible.
    ///
    /// A dedicated migration role is granted <c>BYPASSRLS</c> so later schema migrations and data
    /// backfills are not blocked by the policies; the application's runtime role is explicitly set to
    /// <c>NOBYPASSRLS</c>. Superusers always bypass RLS, so the runtime connection must not use one
    /// for the policies to take effect.
    /// </summary>
    public partial class EnableRowLevelSecurity : Migration
    {
        private const string PolicySuffix = "_org_isolation";

        /// <summary>
        /// Reads <c>app.current_org</c> without erroring when the GUC has never been set
        /// (<c>missing_ok = true</c>) and normalizes the empty string to NULL.
        /// </summary>
        private const string CurrentOrgExpression =
            "NULLIF(current_setting('app.current_org', true), '')::uuid";

        /// <summary>
        /// Every organization-scoped table, its organization column, and whether that column is
        /// nullable.
        ///
        /// A nullable organization column means the row belongs to no organization (user-level AI
        /// keys, user-scoped API tokens, platform-level audit entries, local workspaces created
        /// outside an organization). Those rows are not cross-tenant rows, so the policy keeps them
        /// visible and writable; rows carrying a *different* organization id are still blocked, which
        /// is what Requirements 9.2-9.4 ask for. Tables with a NOT NULL organization column use plain
        /// equality.
        /// </summary>
        private static readonly (string Table, string Column, bool Nullable)[] OrgScopedTables =
        {
            ("access_audit_logs", "organization_id", false),
            ("environment_configs", "organization_id", false),
            ("export_destinations", "organization_id", false),
            ("group_mappings", "organization_id", false),
            ("infra_designs", "organization_id", false),
            ("organization_members", "organization_id", false),
            ("policy_sets", "organization_id", false),
            ("registry_modules", "organization_id", false),
            ("retention_policies", "organization_id", false),
            ("run_triggers", "organization_id", false),
            ("sso_configurations", "organization_id", false),
            ("teams", "organization_id", false),
            ("user_invitations", "organization_id", false),
            ("variable_sets", "organization_id", false),
            ("ai_api_keys", "organization_id", true),
            ("api_tokens", "organization_id", true),
            ("audit_logs", "organization_id", true),
            ("webhooks", "organization_id", true),
            ("workspaces", "organization_id", true),
            ("vcs_providers", "platform_organization_id", true),
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            EnsureRoles(migrationBuilder);

            foreach (var (table, column, nullable) in OrgScopedTables)
            {
                var match = $"{column} = {CurrentOrgExpression}";
                var predicate = nullable ? $"({column} IS NULL OR {match})" : match;
                EnablePolicy(migrationBuilder, table, predicate);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The migration role is intentionally left in place: a deployment pipeline may already
            // log in through it, and dropping it here could strand that credential.
            foreach (var (table, _, _) in OrgScopedTables)
            {
                DisablePolicy(migrationBuilder, table);
            }
        }

        private static void EnablePolicy(MigrationBuilder migrationBuilder, string table, string predicate)
        {
            var policy = table + PolicySuffix;

            migrationBuilder.Sql($@"
ALTER TABLE ""{table}"" ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{table}"" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS ""{policy}"" ON ""{table}"";
CREATE POLICY ""{policy}"" ON ""{table}""
    USING ({predicate})
    WITH CHECK ({predicate});");
        }

        private static void DisablePolicy(MigrationBuilder migrationBuilder, string table)
        {
            var policy = table + PolicySuffix;

            migrationBuilder.Sql($@"
DROP POLICY IF EXISTS ""{policy}"" ON ""{table}"";
ALTER TABLE ""{table}"" NO FORCE ROW LEVEL SECURITY;
ALTER TABLE ""{table}"" DISABLE ROW LEVEL SECURITY;");
        }

        /// <summary>
        /// Creates (or updates) the dedicated migration role with <c>BYPASSRLS</c> and clears any
        /// bypass from the runtime role. Both names default to the deployment values and can be
        /// overridden per environment with the <c>platform.migration_role</c> /
        /// <c>platform.runtime_role</c> settings. The block is idempotent and degrades to a NOTICE
        /// when the connected user cannot manage roles, so environments that provision roles out of
        /// band (managed PostgreSQL, IaC) are not blocked by this migration.
        /// </summary>
        private static void EnsureRoles(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DO $$
DECLARE
    migration_role text := COALESCE(NULLIF(current_setting('platform.migration_role', true), ''), 'platform_migrator');
    runtime_role   text := COALESCE(NULLIF(current_setting('platform.runtime_role', true), ''), 'platform');
    can_manage_roles boolean;
BEGIN
    SELECT rolsuper OR rolcreaterole INTO can_manage_roles
    FROM pg_roles WHERE rolname = current_user;

    IF NOT COALESCE(can_manage_roles, false) THEN
        RAISE NOTICE 'Skipping role setup: % cannot manage roles. Ensure % has BYPASSRLS and % has NOBYPASSRLS.',
            current_user, migration_role, runtime_role;
        RETURN;
    END IF;

    -- Dedicated migration role: no login of its own; grant it to the deploy login role and
    -- SET ROLE to it for migrations that backfill data (role attributes are not inherited).
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = migration_role) THEN
        EXECUTE format('CREATE ROLE %I NOLOGIN BYPASSRLS', migration_role);
    ELSE
        EXECUTE format('ALTER ROLE %I BYPASSRLS', migration_role);
    END IF;

    -- The runtime role must never bypass the policies. Superusers bypass RLS unconditionally and
    -- cannot be fixed by ALTER ROLE, so flag that case instead of silently leaving RLS ineffective.
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = runtime_role) THEN
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = runtime_role AND rolsuper) THEN
            RAISE WARNING 'Runtime role % is a superuser and will bypass row-level security.', runtime_role;
        ELSE
            EXECUTE format('ALTER ROLE %I NOBYPASSRLS', runtime_role);
        END IF;
    END IF;
END
$$;");
        }
    }
}

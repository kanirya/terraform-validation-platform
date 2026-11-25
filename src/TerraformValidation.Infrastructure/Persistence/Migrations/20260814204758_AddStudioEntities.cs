using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TerraformValidation.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioEntities : Migration
    {
        private const string PolicySuffix = "_org_isolation";

        /// <summary>
        /// Reads <c>app.current_org</c> without erroring when the GUC has never been set and
        /// normalizes the empty string to NULL, matching <c>EnableRowLevelSecurity</c>.
        /// </summary>
        private const string CurrentOrgExpression =
            "NULLIF(current_setting('app.current_org', true), '')::uuid";

        /// <summary>
        /// The Studio tables introduced by this migration. Every one carries a NOT NULL
        /// <c>organization_id</c>, so a plain equality predicate on the org context suffices.
        /// </summary>
        private static readonly string[] StudioOrgScopedTables =
        {
            "components",
            "component_instances",
            "component_variants",
            "libraries",
            "library_versions",
            "design_versions",
            "design_branches",
            "design_comments",
            "comment_replies",
            "design_collaborators",
            "share_links",
            "plugin_installations",
            "review_states",
            "plan_quotas",
        };

        private static void EnablePolicy(MigrationBuilder migrationBuilder, string table)
        {
            var policy = table + PolicySuffix;
            var predicate = $"organization_id = {CurrentOrgExpression}";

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

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "components",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_design_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    definition_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_components", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "design_branches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    source_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    head_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_design_branches", x => x.id);
                    table.ForeignKey(
                        name: "FK_design_branches_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "design_collaborators",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_design_collaborators", x => x.id);
                    table.ForeignKey(
                        name: "FK_design_collaborators_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "design_comments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    anchor_node_id = table.Column<Guid>(type: "uuid", nullable: true),
                    anchor_x = table.Column<double>(type: "double precision", nullable: true),
                    anchor_y = table.Column<double>(type: "double precision", nullable: true),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    resolved = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_design_comments", x => x.id);
                    table.ForeignKey(
                        name: "FK_design_comments_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "design_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_autosave = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_design_versions", x => x.id);
                    table.ForeignKey(
                        name: "FK_design_versions_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "libraries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_libraries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "plan_quotas",
                columns: table => new
                {
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    max_designs = table.Column<int>(type: "integer", nullable: false),
                    max_collaborators_per_design = table.Column<int>(type: "integer", nullable: false),
                    max_plugins = table.Column<int>(type: "integer", nullable: false),
                    max_library_versions = table.Column<int>(type: "integer", nullable: false),
                    max_nodes_per_design = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plan_quotas", x => x.organization_id);
                });

            migrationBuilder.CreateTable(
                name: "plugin_installations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    marketplace_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    granted_capabilities_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    installed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plugin_installations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "review_states",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    requested_reviewers = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    approvals = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    changes_requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_review_states", x => x.id);
                    table.ForeignKey(
                        name: "FK_review_states_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "share_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    public_read_only = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_share_links", x => x.id);
                    table.ForeignKey(
                        name: "FK_share_links_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "component_instances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    design_id = table.Column<Guid>(type: "uuid", nullable: false),
                    component_id = table.Column<Guid>(type: "uuid", nullable: false),
                    library_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    overrides_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    selected_variant = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    position_x = table.Column<double>(type: "double precision", nullable: false),
                    position_y = table.Column<double>(type: "double precision", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_component_instances", x => x.id);
                    table.ForeignKey(
                        name: "FK_component_instances_components_component_id",
                        column: x => x.component_id,
                        principalTable: "components",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_component_instances_infra_designs_design_id",
                        column: x => x.design_id,
                        principalTable: "infra_designs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "component_variants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    component_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    config_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_component_variants", x => x.id);
                    table.ForeignKey(
                        name: "FK_component_variants_components_component_id",
                        column: x => x.component_id,
                        principalTable: "components",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comment_replies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    comment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_comment_replies", x => x.id);
                    table.ForeignKey(
                        name: "FK_comment_replies_design_comments_comment_id",
                        column: x => x.comment_id,
                        principalTable: "design_comments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "library_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    library_id = table.Column<Guid>(type: "uuid", nullable: false),
                    component_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sem_ver = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    published_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    published_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_library_versions", x => x.id);
                    table.ForeignKey(
                        name: "FK_library_versions_libraries_library_id",
                        column: x => x.library_id,
                        principalTable: "libraries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_design_nodes_design_terraform_name",
                table: "design_nodes",
                columns: new[] { "design_id", "terraform_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_comment_replies_comment_created",
                table: "comment_replies",
                columns: new[] { "comment_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_comment_replies_org_id",
                table: "comment_replies",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_component_instances_component_id",
                table: "component_instances",
                column: "component_id");

            migrationBuilder.CreateIndex(
                name: "ix_component_instances_design_id",
                table: "component_instances",
                column: "design_id");

            migrationBuilder.CreateIndex(
                name: "ix_component_instances_org_id",
                table: "component_instances",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_component_variants_component_id",
                table: "component_variants",
                column: "component_id");

            migrationBuilder.CreateIndex(
                name: "ix_component_variants_org_id",
                table: "component_variants",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_components_org_id",
                table: "components",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_design_branches_design_id",
                table: "design_branches",
                column: "design_id");

            migrationBuilder.CreateIndex(
                name: "ix_design_branches_org_id",
                table: "design_branches",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_design_collaborators_org_id",
                table: "design_collaborators",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_design_collaborators_design_user",
                table: "design_collaborators",
                columns: new[] { "design_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_design_comments_design_id",
                table: "design_comments",
                column: "design_id");

            migrationBuilder.CreateIndex(
                name: "ix_design_comments_org_id",
                table: "design_comments",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_design_versions_branch_id",
                table: "design_versions",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_design_versions_design_id_created_at",
                table: "design_versions",
                columns: new[] { "design_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_design_versions_org_id",
                table: "design_versions",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_libraries_org_id",
                table: "libraries",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_versions_library_id",
                table: "library_versions",
                column: "library_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_versions_org_id",
                table: "library_versions",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_library_versions_library_semver",
                table: "library_versions",
                columns: new[] { "library_id", "sem_ver" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_plugin_installations_org_id",
                table: "plugin_installations",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_plugin_installations_org_marketplace",
                table: "plugin_installations",
                columns: new[] { "organization_id", "marketplace_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_review_states_org_id",
                table: "review_states",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_review_states_design_id",
                table: "review_states",
                column: "design_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_share_links_design_id",
                table: "share_links",
                column: "design_id");

            migrationBuilder.CreateIndex(
                name: "ix_share_links_org_id",
                table: "share_links",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_share_links_token",
                table: "share_links",
                column: "token",
                unique: true);

            // Defense-in-depth org isolation for every new Studio table, mirroring
            // EnableRowLevelSecurity (AC 21.1, 23.6). Each table's organization_id is NOT NULL, so a
            // plain equality predicate on the app.current_org session GUC governs both reads (USING)
            // and writes (WITH CHECK). When the GUC is unset, NULLIF yields NULL and no rows match.
            foreach (var table in StudioOrgScopedTables)
            {
                EnablePolicy(migrationBuilder, table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in StudioOrgScopedTables)
            {
                DisablePolicy(migrationBuilder, table);
            }

            migrationBuilder.DropTable(
                name: "comment_replies");

            migrationBuilder.DropTable(
                name: "component_instances");

            migrationBuilder.DropTable(
                name: "component_variants");

            migrationBuilder.DropTable(
                name: "design_branches");

            migrationBuilder.DropTable(
                name: "design_collaborators");

            migrationBuilder.DropTable(
                name: "design_versions");

            migrationBuilder.DropTable(
                name: "library_versions");

            migrationBuilder.DropTable(
                name: "plan_quotas");

            migrationBuilder.DropTable(
                name: "plugin_installations");

            migrationBuilder.DropTable(
                name: "review_states");

            migrationBuilder.DropTable(
                name: "share_links");

            migrationBuilder.DropTable(
                name: "design_comments");

            migrationBuilder.DropTable(
                name: "components");

            migrationBuilder.DropTable(
                name: "libraries");

            migrationBuilder.DropIndex(
                name: "ux_design_nodes_design_terraform_name",
                table: "design_nodes");
        }
    }
}

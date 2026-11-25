using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TerraformValidation.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEditorPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "editor_preferences",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    theme = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, defaultValue: "terraform-dark"),
                    font_size = table.Column<int>(type: "integer", nullable: false, defaultValue: 14),
                    tab_size = table.Column<int>(type: "integer", nullable: false, defaultValue: 2),
                    keymap = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "default"),
                    layout_json = table.Column<string>(type: "jsonb", nullable: false, defaultValue: "{}"),
                    updated_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_editor_preferences", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_editor_preferences_user_id",
                table: "editor_preferences",
                column: "user_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "editor_preferences");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TerraformValidation.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddManagedSecretColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "dek_wrapped",
                table: "sso_configurations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kek_key_id",
                table: "sso_configurations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "kek_version",
                table: "sso_configurations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_auth_tag",
                table: "sso_configurations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_ciphertext",
                table: "sso_configurations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "secret_migrated",
                table: "sso_configurations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_nonce",
                table: "sso_configurations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "dek_wrapped",
                table: "export_destinations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kek_key_id",
                table: "export_destinations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "kek_version",
                table: "export_destinations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_auth_tag",
                table: "export_destinations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_ciphertext",
                table: "export_destinations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "secret_migrated",
                table: "export_destinations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_nonce",
                table: "export_destinations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "dek_wrapped",
                table: "ai_api_keys",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kek_key_id",
                table: "ai_api_keys",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "kek_version",
                table: "ai_api_keys",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_auth_tag",
                table: "ai_api_keys",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_ciphertext",
                table: "ai_api_keys",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "secret_migrated",
                table: "ai_api_keys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "secret_nonce",
                table: "ai_api_keys",
                type: "bytea",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "dek_wrapped",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "kek_key_id",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "kek_version",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "secret_auth_tag",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "secret_ciphertext",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "secret_migrated",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "secret_nonce",
                table: "sso_configurations");

            migrationBuilder.DropColumn(
                name: "dek_wrapped",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "kek_key_id",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "kek_version",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "secret_auth_tag",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "secret_ciphertext",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "secret_migrated",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "secret_nonce",
                table: "export_destinations");

            migrationBuilder.DropColumn(
                name: "dek_wrapped",
                table: "ai_api_keys");

            migrationBuilder.DropColumn(
                name: "kek_key_id",
                table: "ai_api_keys");

            migrationBuilder.DropColumn(
                name: "kek_version",
                table: "ai_api_keys");

            migrationBuilder.DropColumn(
                name: "secret_auth_tag",
                table: "ai_api_keys");

            migrationBuilder.DropColumn(
                name: "secret_ciphertext",
                table: "ai_api_keys");

            migrationBuilder.DropColumn(
                name: "secret_migrated",
                table: "ai_api_keys");

            migrationBuilder.DropColumn(
                name: "secret_nonce",
                table: "ai_api_keys");
        }
    }
}

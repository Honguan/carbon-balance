using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GlobalFactorCatalogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "organization_id",
                schema: "app",
                table: "emission_factor_versions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "source_record_key",
                schema: "app",
                table: "emission_factor_versions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "organization_factor_settings",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    factor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hidden = table.Column<bool>(type: "boolean", nullable: false),
                    alias = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    allowed_activity_kinds = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    override_factor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_organization_factor_settings", x => x.id);
                    table.ForeignKey(
                        name: "fk_organization_factor_settings_organizations_organization_id",
                        column: x => x.organization_id,
                        principalSchema: "app",
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_emission_factor_versions_source_reference_source_record_key",
                schema: "app",
                table: "emission_factor_versions",
                columns: new[] { "source_reference", "source_record_key" },
                unique: true,
                filter: "organization_id IS NULL AND publication_status = 'Published' AND source_record_key <> ''");

            migrationBuilder.CreateIndex(
                name: "ix_organization_factor_settings_organization_id_factor_id",
                schema: "app",
                table: "organization_factor_settings",
                columns: new[] { "organization_id", "factor_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Global versions have no organization to return to; refuse rather than orphan them or the activities using them.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM app.emission_factor_versions WHERE organization_id IS NULL) THEN
                        RAISE EXCEPTION 'global factor versions exist; restore from backup instead of rolling back GlobalFactorCatalogue';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "organization_factor_settings",
                schema: "app");

            migrationBuilder.DropIndex(
                name: "ix_emission_factor_versions_source_reference_source_record_key",
                schema: "app",
                table: "emission_factor_versions");

            migrationBuilder.DropColumn(
                name: "source_record_key",
                schema: "app",
                table: "emission_factor_versions");

            migrationBuilder.AlterColumn<Guid>(
                name: "organization_id",
                schema: "app",
                table: "emission_factor_versions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}

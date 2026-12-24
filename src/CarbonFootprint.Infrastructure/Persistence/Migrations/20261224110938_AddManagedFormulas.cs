using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddManagedFormulas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "managed_formula_id",
                schema: "app",
                table: "activity_data_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "managed_formulas",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    formula_key = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    activity_kind = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    expression = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    inputs_json = table.Column<string>(type: "jsonb", nullable: false),
                    output_unit_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    basis = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    test_cases_json = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    review_comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    withdrawn_by = table.Column<Guid>(type: "uuid", nullable: true),
                    withdrawn_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    withdrawal_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_managed_formulas", x => x.id);
                    table.ForeignKey(
                        name: "fk_managed_formulas_organizations_organization_id",
                        column: x => x.organization_id,
                        principalSchema: "app",
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_activity_data_versions_managed_formula_id",
                schema: "app",
                table: "activity_data_versions",
                column: "managed_formula_id");

            migrationBuilder.CreateIndex(
                name: "ix_managed_formulas_formula_key_version_number",
                schema: "app",
                table: "managed_formulas",
                columns: new[] { "formula_key", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_managed_formulas_organization_id_status",
                schema: "app",
                table: "managed_formulas",
                columns: new[] { "organization_id", "status" });

            migrationBuilder.AddForeignKey(
                name: "fk_activity_data_versions_managed_formulas_managed_formula_id",
                schema: "app",
                table: "activity_data_versions",
                column: "managed_formula_id",
                principalSchema: "app",
                principalTable: "managed_formulas",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE FUNCTION app.protect_managed_formulas() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    decision text[] := ARRAY['status', 'reviewed_by', 'reviewed_at', 'review_comment', 'withdrawn_by', 'withdrawn_at', 'withdrawal_reason'];
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.status <> 'Draft' THEN
                            RAISE EXCEPTION 'A formula version starts as a draft.' USING ERRCODE = '55000';
                        END IF;
                        RETURN NEW;
                    END IF;
                    IF TG_OP <> 'UPDATE' THEN
                        RAISE EXCEPTION 'Formula versions cannot be removed.' USING ERRCODE = '55000';
                    END IF;
                    IF (to_jsonb(NEW) - decision) IS DISTINCT FROM (to_jsonb(OLD) - decision)
                        OR NOT ((OLD.status = 'Draft' AND NEW.status IN ('Published', 'Rejected') AND NEW.reviewed_by IS DISTINCT FROM OLD.created_by)
                            OR (OLD.status = 'Published' AND NEW.status = 'Withdrawn'
                                AND (NEW.reviewed_by, NEW.reviewed_at, NEW.review_comment) IS NOT DISTINCT FROM (OLD.reviewed_by, OLD.reviewed_at, OLD.review_comment))) THEN
                        RAISE EXCEPTION 'Formula versions are immutable; only a review or a withdrawal may be recorded.' USING ERRCODE = '55000';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER managed_formulas_protect BEFORE INSERT OR UPDATE OR DELETE ON app.managed_formulas
                    FOR EACH ROW EXECUTE FUNCTION app.protect_managed_formulas();
                CREATE TRIGGER managed_formulas_no_truncate BEFORE TRUNCATE ON app.managed_formulas
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_managed_formulas();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_activity_data_versions_managed_formulas_managed_formula_id",
                schema: "app",
                table: "activity_data_versions");

            migrationBuilder.DropTable(
                name: "managed_formulas",
                schema: "app");

            migrationBuilder.DropIndex(
                name: "ix_activity_data_versions_managed_formula_id",
                schema: "app",
                table: "activity_data_versions");

            migrationBuilder.DropColumn(
                name: "managed_formula_id",
                schema: "app",
                table: "activity_data_versions");

            migrationBuilder.Sql("DROP FUNCTION app.protect_managed_formulas();");
        }
    }
}

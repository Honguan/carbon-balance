using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VerificationSamples : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "inventory_verification_samples",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    procedure = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    result = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    removed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_verification_samples", x => x.id);
                    table.ForeignKey(
                        name: "fk_inventory_verification_samples_inventory_verifications_veri",
                        column: x => x.verification_id,
                        principalSchema: "app",
                        principalTable: "inventory_verifications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_review_findings_owner_user_id_status",
                schema: "app",
                table: "inventory_review_findings",
                columns: new[] { "owner_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_verification_samples_verification_id",
                schema: "app",
                table: "inventory_verification_samples",
                column: "verification_id");

            // Samples are retained as recorded; an active one may only be marked removed.
            migrationBuilder.Sql("""
                CREATE FUNCTION app.protect_verification_samples() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'Verification samples are retained: DELETE and TRUNCATE are forbidden.' USING ERRCODE = '55000';
                    END IF;
                    IF (to_jsonb(NEW) - 'removed_at' - 'removed_by') IS DISTINCT FROM (to_jsonb(OLD) - 'removed_at' - 'removed_by')
                        OR OLD.removed_at IS NOT NULL THEN
                        RAISE EXCEPTION 'Verification samples are immutable; an active sample may only be marked removed.' USING ERRCODE = '55000';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER inventory_verification_samples_protect BEFORE UPDATE OR DELETE ON app.inventory_verification_samples
                    FOR EACH ROW EXECUTE FUNCTION app.protect_verification_samples();
                CREATE TRIGGER inventory_verification_samples_no_truncate BEFORE TRUNCATE ON app.inventory_verification_samples
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_verification_samples();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_verification_samples",
                schema: "app");

            migrationBuilder.Sql("DROP FUNCTION app.protect_verification_samples();");

            migrationBuilder.DropIndex(
                name: "ix_inventory_review_findings_owner_user_id_status",
                schema: "app",
                table: "inventory_review_findings");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VerifierReadyWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "published_at",
                schema: "app",
                table: "inventory_project_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "revocation_reason",
                schema: "app",
                table: "inventory_project_versions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "revoked_at",
                schema: "app",
                table: "inventory_project_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "valid_until",
                schema: "app",
                table: "inventory_project_versions",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "inventory_review_cycles",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inventory_project_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cycle_number = table.Column<int>(type: "integer", nullable: false),
                    submitted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    readiness_report_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    calculation_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    input_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_comment = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_review_cycles", x => x.id);
                    table.ForeignKey(
                        name: "fk_inventory_review_cycles_inventory_project_versions_inventor",
                        column: x => x.inventory_project_version_id,
                        principalSchema: "app",
                        principalTable: "inventory_project_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_review_findings",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inventory_project_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cycle_number = table.Column<int>(type: "integer", nullable: false),
                    phase = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    severity = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    target_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    response = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    responded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    responded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    resolved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_review_findings", x => x.id);
                    table.ForeignKey(
                        name: "fk_inventory_review_findings_inventory_project_versions_invent",
                        column: x => x.inventory_project_version_id,
                        principalSchema: "app",
                        principalTable: "inventory_project_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_verifications",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inventory_project_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verification_organization = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    verifier_qualification = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    engagement_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    scope = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    verifier_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sampling_plan = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    sampling_records = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    checklist_summary = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    conclusion = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    conclusion_statement = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    statement_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    concluded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_verifications", x => x.id);
                    table.ForeignKey(
                        name: "fk_inventory_verifications_inventory_project_versions_inventor",
                        column: x => x.inventory_project_version_id,
                        principalSchema: "app",
                        principalTable: "inventory_project_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_review_cycles_inventory_project_version_id_cycle_",
                schema: "app",
                table: "inventory_review_cycles",
                columns: new[] { "inventory_project_version_id", "cycle_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inventory_review_findings_inventory_project_version_id_stat",
                schema: "app",
                table: "inventory_review_findings",
                columns: new[] { "inventory_project_version_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_verifications_inventory_project_version_id",
                schema: "app",
                table: "inventory_verifications",
                column: "inventory_project_version_id");

            // Review history is retained: cycles, findings and verifications are never deleted, and a cycle's
            // decision is written once.
            migrationBuilder.Sql("""
                CREATE FUNCTION app.protect_review_rows() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'Review records are retained: DELETE and TRUNCATE are forbidden.' USING ERRCODE = '55000';
                    END IF;
                    IF TG_TABLE_NAME = 'inventory_review_cycles' AND (
                        (to_jsonb(NEW) - 'outcome' - 'decided_by' - 'decided_at' - 'decision_comment')
                            IS DISTINCT FROM (to_jsonb(OLD) - 'outcome' - 'decided_by' - 'decided_at' - 'decision_comment')
                        OR OLD.outcome IS NOT NULL) THEN
                        RAISE EXCEPTION 'A review cycle is immutable once decided.' USING ERRCODE = '55000';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER inventory_review_cycles_protect BEFORE UPDATE OR DELETE ON app.inventory_review_cycles
                    FOR EACH ROW EXECUTE FUNCTION app.protect_review_rows();
                CREATE TRIGGER inventory_review_findings_protect BEFORE DELETE ON app.inventory_review_findings
                    FOR EACH ROW EXECUTE FUNCTION app.protect_review_rows();
                CREATE TRIGGER inventory_verifications_protect BEFORE DELETE ON app.inventory_verifications
                    FOR EACH ROW EXECUTE FUNCTION app.protect_review_rows();
                CREATE TRIGGER inventory_review_cycles_no_truncate BEFORE TRUNCATE ON app.inventory_review_cycles
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_review_rows();
                CREATE TRIGGER inventory_review_findings_no_truncate BEFORE TRUNCATE ON app.inventory_review_findings
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_review_rows();
                CREATE TRIGGER inventory_verifications_no_truncate BEFORE TRUNCATE ON app.inventory_verifications
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_review_rows();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous release only knows Draft/Submitted/ChangesRequested/Approved: map the new states onto those.
            migrationBuilder.Sql("""
                UPDATE app.inventory_project_versions SET workflow_status = 'Submitted'
                    WHERE workflow_status IN ('InReview', 'Resubmitted');
                UPDATE app.inventory_project_versions SET workflow_status = 'Approved'
                    WHERE workflow_status IN ('VerificationRequested', 'UnderVerification', 'Verified', 'Rejected', 'Published', 'Superseded', 'Expired', 'Revoked');
                UPDATE app.organization_memberships SET role = 'Viewer' WHERE role = 'Verifier';
                UPDATE app.organization_invitations SET role = 'Viewer' WHERE role = 'Verifier';
                """);

            migrationBuilder.DropTable(
                name: "inventory_review_cycles",
                schema: "app");

            migrationBuilder.DropTable(
                name: "inventory_review_findings",
                schema: "app");

            migrationBuilder.DropTable(
                name: "inventory_verifications",
                schema: "app");

            migrationBuilder.DropColumn(
                name: "published_at",
                schema: "app",
                table: "inventory_project_versions");

            migrationBuilder.DropColumn(
                name: "revocation_reason",
                schema: "app",
                table: "inventory_project_versions");

            migrationBuilder.DropColumn(
                name: "revoked_at",
                schema: "app",
                table: "inventory_project_versions");

            migrationBuilder.DropColumn(
                name: "valid_until",
                schema: "app",
                table: "inventory_project_versions");

            migrationBuilder.Sql("DROP FUNCTION app.protect_review_rows();");
        }
    }
}

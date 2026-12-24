using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEvidenceRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "evidence_retention_years",
                schema: "app",
                table: "organizations",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "evidence_dispositions",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evidence_dispositions", x => x.id);
                    table.ForeignKey(
                        name: "fk_evidence_dispositions_evidence_document_versions_document_v",
                        column: x => x.document_version_id,
                        principalSchema: "app",
                        principalTable: "evidence_document_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_evidence_dispositions_document_version_id",
                schema: "app",
                table: "evidence_dispositions",
                column: "document_version_id",
                unique: true,
                filter: "status <> 'Rejected'");

            migrationBuilder.CreateIndex(
                name: "ix_evidence_dispositions_organization_id_status",
                schema: "app",
                table: "evidence_dispositions",
                columns: new[] { "organization_id", "status" });

            migrationBuilder.Sql("""
                CREATE FUNCTION app.protect_evidence_dispositions() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.status <> 'Requested'
                        OR (((to_jsonb(NEW) - 'status') - 'decided_by') - 'decided_at') IS DISTINCT FROM (((to_jsonb(OLD) - 'status') - 'decided_by') - 'decided_at') THEN
                        RAISE EXCEPTION 'Evidence dispositions are immutable; only a pending request may be decided.' USING ERRCODE = '55000';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER evidence_dispositions_decide_once BEFORE UPDATE ON app.evidence_dispositions
                    FOR EACH ROW EXECUTE FUNCTION app.protect_evidence_dispositions();
                CREATE TRIGGER evidence_dispositions_no_delete BEFORE DELETE ON app.evidence_dispositions
                    FOR EACH ROW EXECUTE FUNCTION app.protect_evidence_rows();
                CREATE TRIGGER evidence_dispositions_no_truncate BEFORE TRUNCATE ON app.evidence_dispositions
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_evidence_rows();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "evidence_dispositions",
                schema: "app");

            migrationBuilder.DropColumn(
                name: "evidence_retention_years",
                schema: "app",
                table: "organizations");

            migrationBuilder.Sql("DROP FUNCTION app.protect_evidence_dispositions();");
        }
    }
}

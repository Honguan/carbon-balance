using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EvidenceDocumentChains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "evidence_documents",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    coverage_start = table.Column<DateOnly>(type: "date", nullable: true),
                    coverage_end = table.Column<DateOnly>(type: "date", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evidence_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "evidence_document_versions",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    object_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    original_file_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    content_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scan_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    scan_engine = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    scan_engine_version = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    storage_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    retention_locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evidence_document_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_evidence_document_versions_evidence_documents_document_id",
                        column: x => x.document_id,
                        principalSchema: "app",
                        principalTable: "evidence_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "evidence_links",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    removed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evidence_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_evidence_links_evidence_document_versions_document_version_",
                        column: x => x.document_version_id,
                        principalSchema: "app",
                        principalTable: "evidence_document_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_evidence_document_versions_document_id_version_number",
                schema: "app",
                table: "evidence_document_versions",
                columns: new[] { "document_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_evidence_document_versions_organization_id_sha256",
                schema: "app",
                table: "evidence_document_versions",
                columns: new[] { "organization_id", "sha256" });

            migrationBuilder.CreateIndex(
                name: "ix_evidence_links_document_version_id_target_type_target_id",
                schema: "app",
                table: "evidence_links",
                columns: new[] { "document_version_id", "target_type", "target_id" },
                unique: true,
                filter: "removed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_evidence_links_target_type_target_id",
                schema: "app",
                table: "evidence_links",
                columns: new[] { "target_type", "target_id" });
            // Each legacy one-file-per-activity row becomes a document, its first version and one activity link.
            // Deterministic ids keep the upgrade repeatable; the version keeps the legacy file id.
            migrationBuilder.Sql("""
                INSERT INTO app.evidence_documents (id, organization_id, title, category, created_at)
                SELECT md5('evidence-document:' || id::text)::uuid, organization_id, original_file_name, 'Other', created_at
                FROM app.evidence_files;
                INSERT INTO app.evidence_document_versions (id, organization_id, document_id, version_number, object_key,
                    original_file_name, content_type, size_bytes, sha256, scan_status, scan_engine, scan_engine_version,
                    storage_status, uploaded_at, retention_locked_at)
                SELECT f.id, f.organization_id, md5('evidence-document:' || f.id::text)::uuid, 1, f.object_key,
                    f.original_file_name, f.content_type, f.size_bytes, f.sha256, f.scan_status, 'ClamAV', 'unrecorded',
                    'Stored', f.created_at,
                    CASE WHEN p.workflow_status IN ('Submitted', 'Approved') THEN now() END
                FROM app.evidence_files f
                LEFT JOIN app.activity_data_versions a ON a.id = f.activity_data_id
                LEFT JOIN app.inventory_project_versions p ON p.id = a.inventory_project_version_id;
                INSERT INTO app.evidence_links (id, organization_id, document_version_id, target_type, target_id, created_at)
                SELECT md5('evidence-link:' || id::text)::uuid, organization_id, id, 'Activity', activity_data_id, created_at
                FROM app.evidence_files;
                """);

            migrationBuilder.DropTable(
                name: "evidence_files",
                schema: "app");

            // Evidence rows are retained: nothing is deleted, version bytes metadata never changes, a retention lock is
            // set once, and a link can only be marked removed once.
            migrationBuilder.Sql("""
                CREATE FUNCTION app.protect_evidence_rows() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'Evidence records are retained: DELETE and TRUNCATE are forbidden.' USING ERRCODE = '55000';
                    END IF;
                    IF TG_TABLE_NAME = 'evidence_document_versions' THEN
                        IF (to_jsonb(NEW) - 'retention_locked_at') IS DISTINCT FROM (to_jsonb(OLD) - 'retention_locked_at')
                            OR (OLD.retention_locked_at IS NOT NULL AND NEW.retention_locked_at IS DISTINCT FROM OLD.retention_locked_at) THEN
                            RAISE EXCEPTION 'Evidence document versions are immutable; only an unset retention lock may be set.' USING ERRCODE = '55000';
                        END IF;
                    ELSIF TG_TABLE_NAME = 'evidence_links' THEN
                        IF ((to_jsonb(NEW) - 'removed_at') - 'removed_by') IS DISTINCT FROM ((to_jsonb(OLD) - 'removed_at') - 'removed_by')
                            OR OLD.removed_at IS NOT NULL THEN
                            RAISE EXCEPTION 'Evidence links are immutable; an active link may only be marked removed.' USING ERRCODE = '55000';
                        END IF;
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER evidence_document_versions_protect BEFORE UPDATE OR DELETE ON app.evidence_document_versions
                    FOR EACH ROW EXECUTE FUNCTION app.protect_evidence_rows();
                CREATE TRIGGER evidence_links_protect BEFORE UPDATE OR DELETE ON app.evidence_links
                    FOR EACH ROW EXECUTE FUNCTION app.protect_evidence_rows();
                CREATE TRIGGER evidence_documents_protect BEFORE DELETE ON app.evidence_documents
                    FOR EACH ROW EXECUTE FUNCTION app.protect_evidence_rows();
                CREATE TRIGGER evidence_document_versions_no_truncate BEFORE TRUNCATE ON app.evidence_document_versions
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_evidence_rows();
                CREATE TRIGGER evidence_links_no_truncate BEFORE TRUNCATE ON app.evidence_links
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_evidence_rows();
                CREATE TRIGGER evidence_documents_no_truncate BEFORE TRUNCATE ON app.evidence_documents
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_evidence_rows();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "evidence_files",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    activity_data_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    object_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    original_file_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    scan_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evidence_files", x => x.id);
                    table.ForeignKey(
                        name: "fk_evidence_files_activity_data_versions_activity_data_id",
                        column: x => x.activity_data_id,
                        principalSchema: "app",
                        principalTable: "activity_data_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_evidence_files_activity_data_id",
                schema: "app",
                table: "evidence_files",
                column: "activity_data_id");

            migrationBuilder.CreateIndex(
                name: "ix_evidence_files_organization_id_sha256",
                schema: "app",
                table: "evidence_files",
                columns: new[] { "organization_id", "sha256" });

            // Rollback keeps the latest still-linked activity files; factor links and removed links do not fit the old table.
            migrationBuilder.Sql("""
                INSERT INTO app.evidence_files (id, activity_data_id, content_type, created_at, object_key, organization_id,
                    original_file_name, scan_status, sha256, size_bytes)
                SELECT l.id, l.target_id, v.content_type, v.uploaded_at, v.object_key, v.organization_id,
                    v.original_file_name, v.scan_status, v.sha256, v.size_bytes
                FROM app.evidence_links l
                JOIN app.evidence_document_versions v ON v.id = l.document_version_id
                WHERE l.target_type = 'Activity' AND l.removed_at IS NULL;
                """);

            migrationBuilder.DropTable(
                name: "evidence_links",
                schema: "app");

            migrationBuilder.DropTable(
                name: "evidence_document_versions",
                schema: "app");

            migrationBuilder.DropTable(
                name: "evidence_documents",
                schema: "app");

            migrationBuilder.Sql("DROP FUNCTION app.protect_evidence_rows();");
        }
    }
}

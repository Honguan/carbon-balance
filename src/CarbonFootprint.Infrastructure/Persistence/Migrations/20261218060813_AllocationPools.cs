using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarbonFootprint.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllocationPools : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "allocation_pool_id",
                schema: "app",
                table: "activity_data_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "allocation_pools",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pool_key = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    process_description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    period_start = table.Column<DateOnly>(type: "date", nullable: false),
                    period_end = table.Column<DateOnly>(type: "date", nullable: false),
                    method = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    basis_unit_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    valuation_period = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    evidence_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    calculation_basis = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    total_basis = table.Column<decimal>(type: "numeric(28,10)", precision: 28, scale: 10, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_allocation_pools", x => x.id);
                    table.ForeignKey(
                        name: "fk_allocation_pools_facilities_facility_id",
                        column: x => x.facility_id,
                        principalSchema: "app",
                        principalTable: "facilities",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "allocation_pool_shares",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    allocation_pool_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    basis_value = table.Column<decimal>(type: "numeric(28,10)", precision: 28, scale: 10, nullable: false),
                    share = table.Column<decimal>(type: "numeric(18,15)", precision: 18, scale: 15, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_allocation_pool_shares", x => x.id);
                    table.ForeignKey(
                        name: "fk_allocation_pool_shares_allocation_pools_allocation_pool_id",
                        column: x => x.allocation_pool_id,
                        principalSchema: "app",
                        principalTable: "allocation_pools",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_allocation_pool_shares_product_versions_product_version_id",
                        column: x => x.product_version_id,
                        principalSchema: "app",
                        principalTable: "product_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_activity_data_versions_allocation_pool_id",
                schema: "app",
                table: "activity_data_versions",
                column: "allocation_pool_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocation_pool_shares_allocation_pool_id_product_version_id",
                schema: "app",
                table: "allocation_pool_shares",
                columns: new[] { "allocation_pool_id", "product_version_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_allocation_pool_shares_product_version_id",
                schema: "app",
                table: "allocation_pool_shares",
                column: "product_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocation_pools_facility_id",
                schema: "app",
                table: "allocation_pools",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocation_pools_organization_id_pool_key_version_number",
                schema: "app",
                table: "allocation_pools",
                columns: new[] { "organization_id", "pool_key", "version_number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_activity_data_versions_allocation_pools_allocation_pool_id",
                schema: "app",
                table: "activity_data_versions",
                column: "allocation_pool_id",
                principalSchema: "app",
                principalTable: "allocation_pools",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Approved pools are frozen except for being superseded; shares never change after the draft is approved.
            migrationBuilder.Sql("""
                CREATE FUNCTION app.protect_allocation_pools() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE pool_status text;
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'Allocation pools are retained: DELETE and TRUNCATE are forbidden.' USING ERRCODE = '55000';
                    END IF;
                    IF TG_TABLE_NAME = 'allocation_pools' THEN
                        IF OLD.status <> 'Draft' AND (
                            OLD.status = 'Superseded' OR NEW.status <> 'Superseded'
                            OR (to_jsonb(NEW) - 'status' - 'xmin') <> (to_jsonb(OLD) - 'status' - 'xmin')) THEN
                            RAISE EXCEPTION 'Approved allocation pools are immutable.' USING ERRCODE = '55000';
                        END IF;
                    ELSE
                        SELECT status INTO pool_status FROM app.allocation_pools WHERE id = NEW.allocation_pool_id;
                        IF pool_status <> 'Draft' THEN
                            RAISE EXCEPTION 'Shares of an approved allocation pool are immutable.' USING ERRCODE = '55000';
                        END IF;
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER allocation_pools_protect BEFORE UPDATE OR DELETE ON app.allocation_pools
                    FOR EACH ROW EXECUTE FUNCTION app.protect_allocation_pools();
                CREATE TRIGGER allocation_pool_shares_protect BEFORE INSERT OR UPDATE OR DELETE ON app.allocation_pool_shares
                    FOR EACH ROW EXECUTE FUNCTION app.protect_allocation_pools();
                CREATE TRIGGER allocation_pools_no_truncate BEFORE TRUNCATE ON app.allocation_pools
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_allocation_pools();
                CREATE TRIGGER allocation_pool_shares_no_truncate BEFORE TRUNCATE ON app.allocation_pool_shares
                    FOR EACH STATEMENT EXECUTE FUNCTION app.protect_allocation_pools();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_activity_data_versions_allocation_pools_allocation_pool_id",
                schema: "app",
                table: "activity_data_versions");

            migrationBuilder.DropTable(
                name: "allocation_pool_shares",
                schema: "app");

            migrationBuilder.DropTable(
                name: "allocation_pools",
                schema: "app");

            migrationBuilder.DropIndex(
                name: "ix_activity_data_versions_allocation_pool_id",
                schema: "app",
                table: "activity_data_versions");

            migrationBuilder.DropColumn(
                name: "allocation_pool_id",
                schema: "app",
                table: "activity_data_versions");

            migrationBuilder.Sql("DROP FUNCTION app.protect_allocation_pools();");
        }
    }
}

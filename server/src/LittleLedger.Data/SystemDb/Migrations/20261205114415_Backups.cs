using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.SystemDb.Migrations
{
    /// <inheritdoc />
    public partial class Backups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "backup_key_id",
                table: "companies",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "backup_schedule_enabled",
                table: "companies",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sandbox_of",
                table: "companies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "backups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    company_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    file_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    sha_256 = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 64, nullable: false),
                    key_id = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    schema_version = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    app_version = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backups", x => x.id);
                    table.ForeignKey(
                        name: "fk_backups_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_companies_sandbox_of",
                table: "companies",
                column: "sandbox_of");

            migrationBuilder.CreateIndex(
                name: "ix_backups_company_id_created_at",
                table: "backups",
                columns: new[] { "company_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backups");

            migrationBuilder.DropIndex(
                name: "ix_companies_sandbox_of",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "backup_key_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "backup_schedule_enabled",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "sandbox_of",
                table: "companies");
        }
    }
}

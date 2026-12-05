using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.SystemDb.Migrations
{
    /// <inheritdoc />
    public partial class TaxParams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tax_param_packages",
                columns: table => new
                {
                    package_id = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    issued_at = table.Column<string>(type: "TEXT", nullable: false),
                    installed_at = table.Column<string>(type: "TEXT", nullable: false),
                    installed_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    origin = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    param_count = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_param_packages", x => x.package_id);
                });

            migrationBuilder.CreateTable(
                name: "tax_params",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    key = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    value = table.Column<string>(type: "TEXT", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    source = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    package_id = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_params", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tax_params_key_effective_from",
                table: "tax_params",
                columns: new[] { "key", "effective_from" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tax_param_packages");

            migrationBuilder.DropTable(
                name: "tax_params");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.CompanyDb.Migrations
{
    /// <inheritdoc />
    public partial class JournalTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "journal_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    entry_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    memo = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_journal_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "journal_template_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    template_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    line_no = table.Column<short>(type: "INTEGER", nullable: false),
                    account_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    memo = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    debit = table.Column<decimal>(type: "TEXT", nullable: false),
                    credit = table.Column<decimal>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_journal_template_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_journal_template_lines_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_journal_template_lines_journal_templates_template_id",
                        column: x => x.template_id,
                        principalTable: "journal_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_journal_template_lines_account_id",
                table: "journal_template_lines",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_template_lines_template_id_line_no",
                table: "journal_template_lines",
                columns: new[] { "template_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_journal_templates_name",
                table: "journal_templates",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "journal_template_lines");

            migrationBuilder.DropTable(
                name: "journal_templates");
        }
    }
}

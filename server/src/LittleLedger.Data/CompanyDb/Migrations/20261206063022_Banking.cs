using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.CompanyDb.Migrations
{
    /// <inheritdoc />
    public partial class Banking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "bank_account_id",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bank_accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    bank_code = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    account_no_enc = table.Column<string>(type: "TEXT", nullable: false),
                    account_no_last_4 = table.Column<string>(type: "TEXT", maxLength: 4, nullable: false),
                    account_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_accounts_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_statement_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    txn_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    balance = table.Column<decimal>(type: "TEXT", nullable: true),
                    matched_document_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    import_batch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    imported_at = table.Column<string>(type: "TEXT", nullable: false),
                    imported_by = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_statement_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_statement_lines_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_statement_lines_documents_matched_document_id",
                        column: x => x.matched_document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_documents_bank_account_id",
                table: "documents",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_account_id",
                table: "bank_accounts",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_bank_account_id_txn_date",
                table: "bank_statement_lines",
                columns: new[] { "bank_account_id", "txn_date" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_matched_document_id",
                table: "bank_statement_lines",
                column: "matched_document_id");

            migrationBuilder.AddForeignKey(
                name: "fk_documents_bank_accounts_bank_account_id",
                table: "documents",
                column: "bank_account_id",
                principalTable: "bank_accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_documents_bank_accounts_bank_account_id",
                table: "documents");

            migrationBuilder.DropTable(
                name: "bank_statement_lines");

            migrationBuilder.DropTable(
                name: "bank_accounts");

            migrationBuilder.DropIndex(
                name: "ix_documents_bank_account_id",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "bank_account_id",
                table: "documents");
        }
    }
}

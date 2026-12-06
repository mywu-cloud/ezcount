using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.CompanyDb.Migrations
{
    /// <inheritdoc />
    public partial class Receivables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "approved_at",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "approved_by",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lock_expires_at",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "lock_user_id",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "partner_id",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "posted_at",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "posted_by",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "submitted_at",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "submitted_by",
                table: "documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "void_reason",
                table: "documents",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "document_allocations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    line_no = table.Column<short>(type: "INTEGER", nullable: false),
                    journal_line_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    amount = table.Column<decimal>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_allocations", x => x.id);
                    table.ForeignKey(
                        name: "fk_document_allocations_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_document_allocations_journal_lines_journal_line_id",
                        column: x => x.journal_line_id,
                        principalTable: "journal_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "partners",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    tax_id = table.Column<string>(type: "TEXT", maxLength: 8, nullable: true),
                    contact = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    email = table.Column<string>(type: "TEXT", maxLength: 254, nullable: true),
                    address = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    payment_terms_days = table.Column<int>(type: "INTEGER", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partners", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_partner_id",
                table: "journal_lines",
                column: "partner_id");

            migrationBuilder.CreateIndex(
                name: "ix_documents_partner_id",
                table: "documents",
                column: "partner_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_allocations_document_id_line_no",
                table: "document_allocations",
                columns: new[] { "document_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_allocations_journal_line_id",
                table: "document_allocations",
                column: "journal_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_partners_name",
                table: "partners",
                column: "name");

            migrationBuilder.AddForeignKey(
                name: "fk_documents_partners_partner_id",
                table: "documents",
                column: "partner_id",
                principalTable: "partners",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_documents_partners_partner_id",
                table: "documents");

            migrationBuilder.DropTable(
                name: "document_allocations");

            migrationBuilder.DropTable(
                name: "partners");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_partner_id",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_documents_partner_id",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "approved_at",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "approved_by",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "lock_expires_at",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "lock_user_id",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "partner_id",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "posted_at",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "posted_by",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "submitted_at",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "submitted_by",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "void_reason",
                table: "documents");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.CompanyDb.Migrations
{
    /// <inheritdoc />
    public partial class Withholdings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "withholdings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    income_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    payee_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    payee_id_enc = table.Column<string>(type: "TEXT", nullable: false),
                    payee_id_masked = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    payee_address = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    pay_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    period_from = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    period_to = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    gross_amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    withholding_tax = table.Column<decimal>(type: "TEXT", nullable: false),
                    nhi_supplement = table.Column<decimal>(type: "TEXT", nullable: false),
                    nhi_exempt = table.Column<bool>(type: "INTEGER", nullable: false),
                    detail_code = table.Column<string>(type: "TEXT", maxLength: 12, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_withholdings", x => x.id);
                    table.ForeignKey(
                        name: "fk_withholdings_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_withholdings_document_id",
                table: "withholdings",
                column: "document_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_withholdings_pay_date",
                table: "withholdings",
                column: "pay_date");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "withholdings");
        }
    }
}

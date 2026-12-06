using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.CompanyDb.Migrations
{
    /// <inheritdoc />
    public partial class AttachmentBlobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "attachment_blobs",
                columns: table => new
                {
                    sha_256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    content = table.Column<byte[]>(type: "BLOB", nullable: false),
                    size = table.Column<long>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_attachment_blobs", x => x.sha_256);
                });

            // Move the bytes into one blob per distinct file before the column goes (B10 去重).
            migrationBuilder.Sql(
                "INSERT OR IGNORE INTO attachment_blobs (sha_256, content, size, created_at) " +
                "SELECT sha_256, content, size, MIN(uploaded_at) FROM attachments GROUP BY sha_256;");

            migrationBuilder.DropColumn(
                name: "content",
                table: "attachments");

            migrationBuilder.CreateIndex(
                name: "ix_attachments_sha_256",
                table: "attachments",
                column: "sha_256");

            migrationBuilder.AddForeignKey(
                name: "fk_attachments_attachment_blobs_sha_256",
                table: "attachments",
                column: "sha_256",
                principalTable: "attachment_blobs",
                principalColumn: "sha_256",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_attachments_attachment_blobs_sha_256",
                table: "attachments");

            migrationBuilder.DropTable(
                name: "attachment_blobs");

            migrationBuilder.DropIndex(
                name: "ix_attachments_sha_256",
                table: "attachments");

            migrationBuilder.AddColumn<byte[]>(
                name: "content",
                table: "attachments",
                type: "BLOB",
                nullable: false,
                defaultValue: new byte[0]);
        }
    }
}

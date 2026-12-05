using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleLedger.Data.SystemDb.Migrations
{
    /// <inheritdoc />
    public partial class RoleVersionAndAuditorView : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "roles",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                collation: "NOCASE",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 50);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "roles",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.InsertData(
                table: "role_permissions",
                columns: new[] { "action", "module", "role_id" },
                values: new object[] { "view", "system", new Guid("0193a000-0000-7000-8000-000000000007") });

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000001"),
                column: "version",
                value: 1);

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000002"),
                column: "version",
                value: 1);

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000003"),
                column: "version",
                value: 1);

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000004"),
                column: "version",
                value: 1);

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000005"),
                column: "version",
                value: 1);

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000006"),
                column: "version",
                value: 1);

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000007"),
                columns: new[] { "description", "version" },
                values: new object[] { "唯讀查詢與匯出，不含薪資；可查詢稽核日誌", 1 });

            migrationBuilder.CreateIndex(
                name: "ix_roles_name",
                table: "roles",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_roles_name",
                table: "roles");

            migrationBuilder.DeleteData(
                table: "role_permissions",
                keyColumns: new[] { "action", "module", "role_id" },
                keyValues: new object[] { "view", "system", new Guid("0193a000-0000-7000-8000-000000000007") });

            migrationBuilder.DropColumn(
                name: "version",
                table: "roles");

            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "roles",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 50,
                oldCollation: "NOCASE");

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("0193a000-0000-7000-8000-000000000007"),
                column: "description",
                value: "唯讀查詢與匯出，不含薪資");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace LittleLedger.Data.SystemDb.Migrations
{
    /// <inheritdoc />
    public partial class InitialSystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    company_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    at = table.Column<string>(type: "TEXT", nullable: false),
                    device = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    action = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    entity = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    entity_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    before = table.Column<string>(type: "TEXT", nullable: true),
                    after = table.Column<string>(type: "TEXT", nullable: true),
                    prev_hash = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 64, nullable: false),
                    hash = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "companies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    short_name = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    tax_id = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 8, nullable: true),
                    tax_reg_no = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 9, nullable: true),
                    org_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    vat_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    owner_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    address = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    fiscal_start_month = table.Column<short>(type: "INTEGER", nullable: false),
                    start_period = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 7, nullable: false),
                    edition = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    db_location = table.Column<string>(type: "TEXT", nullable: false),
                    logo_blob = table.Column<string>(type: "TEXT", nullable: true),
                    seal_blob = table.Column<string>(type: "TEXT", nullable: true),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_companies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "licenses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    license_blob = table.Column<string>(type: "TEXT", nullable: false),
                    edition = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    seats = table.Column<short>(type: "INTEGER", nullable: false),
                    max_companies = table.Column<short>(type: "INTEGER", nullable: false),
                    expires_at = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    updates_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    last_verified_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_licenses", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    is_builtin = table.Column<bool>(type: "INTEGER", nullable: false),
                    description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_roles", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    username = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false, collation: "NOCASE"),
                    display_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    email = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    password_hash = table.Column<string>(type: "TEXT", nullable: false),
                    totp_secret_enc = table.Column<string>(type: "TEXT", nullable: true),
                    must_change_password = table.Column<bool>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    expires_at = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    failed_logins = table.Column<short>(type: "INTEGER", nullable: false),
                    locked_until = table.Column<string>(type: "TEXT", nullable: true),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "role_permissions",
                columns: table => new
                {
                    role_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    module = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    action = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_permissions", x => new { x.role_id, x.module, x.action });
                    table.ForeignKey(
                        name: "fk_role_permissions_roles_role_id",
                        column: x => x.role_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_company_roles",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    company_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    role_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    dept_scope = table.Column<string>(type: "TEXT", nullable: true),
                    warehouse_scope = table.Column<string>(type: "TEXT", nullable: true),
                    approve_limit = table.Column<decimal>(type: "TEXT", nullable: true),
                    can_view_sensitive = table.Column<bool>(type: "INTEGER", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_company_roles", x => new { x.user_id, x.company_id });
                    table.ForeignKey(
                        name: "fk_user_company_roles_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_company_roles_roles_role_id",
                        column: x => x.role_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_company_roles_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "roles",
                columns: new[] { "id", "description", "is_builtin", "name" },
                values: new object[,]
                {
                    { new Guid("0193a000-0000-7000-8000-000000000001"), "所有模組的全部權限，含系統設定、使用者與權限", true, "系統管理員" },
                    { new Guid("0193a000-0000-7000-8000-000000000002"), "總帳與收支全部權限，其他模組查詢與審核", true, "會計主管" },
                    { new Guid("0193a000-0000-7000-8000-000000000003"), "輸入與修改傳票、收支記帳", true, "會計人員" },
                    { new Guid("0193a000-0000-7000-8000-000000000004"), "銷售與應收、開立電子發票", true, "業務／門市" },
                    { new Guid("0193a000-0000-7000-8000-000000000005"), "採購與應付、庫存", true, "採購／倉管" },
                    { new Guid("0193a000-0000-7000-8000-000000000006"), "薪資人事", true, "人資" },
                    { new Guid("0193a000-0000-7000-8000-000000000007"), "唯讀查詢與匯出，不含薪資", true, "查帳者（唯讀）" }
                });

            migrationBuilder.InsertData(
                table: "role_permissions",
                columns: new[] { "action", "module", "role_id" },
                values: new object[,]
                {
                    { "approve", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "cashbook", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "einvoice", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "gl", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "inventory", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "payroll", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "purchase", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "sales", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "create", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "delete", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "export", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "post", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "update", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "view", "system", new Guid("0193a000-0000-7000-8000-000000000001") },
                    { "approve", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "create", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "delete", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "post", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "update", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "cashbook", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "approve", "einvoice", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "einvoice", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "einvoice", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "approve", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "create", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "delete", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "post", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "update", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "gl", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "inventory", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "inventory", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "payroll", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "approve", "purchase", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "purchase", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "post", "purchase", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "purchase", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "report", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "approve", "sales", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "export", "sales", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "post", "sales", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "view", "sales", new Guid("0193a000-0000-7000-8000-000000000002") },
                    { "create", "cashbook", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "update", "cashbook", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "cashbook", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "einvoice", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "create", "gl", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "export", "gl", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "update", "gl", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "gl", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "inventory", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "purchase", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "export", "report", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "view", "sales", new Guid("0193a000-0000-7000-8000-000000000003") },
                    { "create", "einvoice", new Guid("0193a000-0000-7000-8000-000000000004") },
                    { "view", "einvoice", new Guid("0193a000-0000-7000-8000-000000000004") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000004") },
                    { "create", "sales", new Guid("0193a000-0000-7000-8000-000000000004") },
                    { "update", "sales", new Guid("0193a000-0000-7000-8000-000000000004") },
                    { "view", "sales", new Guid("0193a000-0000-7000-8000-000000000004") },
                    { "create", "inventory", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "delete", "inventory", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "update", "inventory", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "view", "inventory", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "create", "purchase", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "update", "purchase", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "view", "purchase", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000005") },
                    { "create", "payroll", new Guid("0193a000-0000-7000-8000-000000000006") },
                    { "delete", "payroll", new Guid("0193a000-0000-7000-8000-000000000006") },
                    { "export", "payroll", new Guid("0193a000-0000-7000-8000-000000000006") },
                    { "update", "payroll", new Guid("0193a000-0000-7000-8000-000000000006") },
                    { "view", "payroll", new Guid("0193a000-0000-7000-8000-000000000006") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000006") },
                    { "export", "cashbook", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "cashbook", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "export", "einvoice", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "einvoice", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "export", "gl", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "gl", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "export", "inventory", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "inventory", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "export", "purchase", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "purchase", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "export", "report", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "report", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "export", "sales", new Guid("0193a000-0000-7000-8000-000000000007") },
                    { "view", "sales", new Guid("0193a000-0000-7000-8000-000000000007") }
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_at",
                table: "audit_log",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_entity_entity_id",
                table: "audit_log",
                columns: new[] { "entity", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_user_company_roles_company_id",
                table: "user_company_roles",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_company_roles_role_id",
                table: "user_company_roles",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_username",
                table: "users",
                column: "username",
                unique: true);

            // audit_log is append-only (CLAUDE.md rule 5).
            migrationBuilder.Sql("""
                CREATE TRIGGER audit_log_no_update BEFORE UPDATE ON audit_log
                BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER audit_log_no_delete BEFORE DELETE ON audit_log
                BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS audit_log_no_update;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS audit_log_no_delete;");

            migrationBuilder.DropTable(
                name: "audit_log");

            migrationBuilder.DropTable(
                name: "licenses");

            migrationBuilder.DropTable(
                name: "role_permissions");

            migrationBuilder.DropTable(
                name: "user_company_roles");

            migrationBuilder.DropTable(
                name: "companies");

            migrationBuilder.DropTable(
                name: "roles");

            migrationBuilder.DropTable(
                name: "users");
        }
    }
}

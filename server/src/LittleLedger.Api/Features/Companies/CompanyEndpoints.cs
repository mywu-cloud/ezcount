using System.Globalization;
using System.Security.Claims;
using LittleLedger.Api.Security;
using LittleLedger.Core.Security;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Licensing;
using LittleLedger.Core.Trial;
using LittleLedger.Core.Validation;
using LittleLedger.Data;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Companies;

// Permissions per 04-api.md: system.update; listing and reading are limited to member companies.
public static class CompanyEndpoints
{
    public static IEndpointRouteBuilder MapCompanyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/companies").WithTags("Companies");
        // Members see their own companies; system.view sees all (needed to assign users).
        group.MapGet("/", ListAsync).RequireSignedIn();
        group.MapPost("/", CreateAsync)
            .RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany, allowWhenNoCompanies: true);
        group.MapGet("/{cid:guid}", GetAsync).RequireSignedIn();
        group.MapPut("/{cid:guid}", UpdateAsync).RequirePermission(Modules.System, PermissionAction.Update);
        return app;
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal, SystemDbContext db, PermissionService permissions, CancellationToken ct)
    {
        var userId = principal.RequiredUserId();
        var query = db.Companies.AsNoTracking();
        if (!await permissions.HasAsync(userId, Modules.System, PermissionAction.View, null, ct))
            query = query.Where(c => db.UserCompanyRoles.Any(r => r.CompanyId == c.Id && r.UserId == userId));
        var companies = await query.OrderBy(c => c.Name).ToListAsync(ct);
        return Results.Ok(companies.Select(CompanyDto.From));
    }

    private static async Task<IResult> GetAsync(
        Guid cid, ClaimsPrincipal principal, SystemDbContext db, PermissionService permissions, HttpResponse response, CancellationToken ct)
    {
        var userId = principal.RequiredUserId();
        if (!await permissions.IsMemberAsync(userId, cid, ct) &&
            !await permissions.HasAsync(userId, Modules.System, PermissionAction.View, null, ct))
            throw PermissionService.Forbidden(Modules.System, PermissionAction.View);
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct)
                      ?? throw ApiErrors.NotFound("公司");
        Versioning.SetETag(response, company.Version);
        return Results.Ok(CompanyDto.From(company));
    }

    private static async Task<IResult> CreateAsync(
        CompanyInput input,
        ClaimsPrincipal principal,
        SystemDbContext db,
        AuditWriter audit,
        IEditionProvider editions,
        StorageOptions storage,
        TimeProvider clock,
        HttpResponse response,
        CancellationToken ct)
    {
        Validate(input);
        var edition = await editions.GetCurrentEditionAsync(ct);
        var limits = await editions.GetLimitsAsync(ct);

        var company = await db.InWriteTransactionAsync(async () =>
        {
            // Restore-drill sandboxes do not count toward the trial's single company or the licence's books.
            var books = await db.Companies.CountAsync(c => c.SandboxOf == null, ct);
            TrialGuard.EnsureCanCreateCompany(edition, books);
            LicenseGuard.EnsureCanAddBook(limits, books);

            var now = clock.GetUtcNow();
            var id = Guid.CreateVersion7();
            var entity = new Company
            {
                Id = id,
                Edition = edition,
                DbLocation = storage.CompanyBookPath(id),
                CreatedAt = now,
                CreatedBy = principal.UserId(),
                UpdatedAt = now,
                UpdatedBy = principal.UserId(),
            };
            Apply(entity, input);
            db.Companies.Add(entity);

            // The creator administers the new company; otherwise nobody could manage it.
            var creatorRole = new UserCompanyRole
            {
                UserId = principal.RequiredUserId(),
                CompanyId = id,
                RoleId = BuiltInRoles.AdministratorId,
                CanViewSensitive = true,
                CreatedAt = now,
                CreatedBy = principal.UserId(),
                UpdatedAt = now,
                UpdatedBy = principal.UserId(),
            };
            db.UserCompanyRoles.Add(creatorRole);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "company", id.ToString(), null, CompanyDto.From(entity), companyId: id, userId: principal.UserId(), ct: ct);
            await audit.AppendAsync("create", "user_company_role", $"{creatorRole.UserId}/{id}", null,
                Features.Users.CompanyRoleDto.From(creatorRole), companyId: id, userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, company.Version);
        return Results.Created($"/api/v1/companies/{company.Id}", CompanyDto.From(company));
    }

    private static async Task<IResult> UpdateAsync(
        Guid cid,
        CompanyInput input,
        ClaimsPrincipal principal,
        SystemDbContext db,
        CompanyBooks books,
        AuditWriter audit,
        TimeProvider clock,
        HttpRequest request,
        HttpResponse response,
        CancellationToken ct)
    {
        var expectedVersion = Versioning.RequireIfMatch(request);
        Validate(input);

        // Once a month is closed (B7) the start month and fiscal year are fixed: moving them would
        // change which months exist and which month ends the year (年結).
        var current = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (current.SandboxOf is null && (current.StartPeriod != input.StartPeriod!.Trim() || current.FiscalStartMonth != (input.FiscalStartMonth ?? 1)))
        {
            await using var book = await books.OpenAsync(cid, current.DbLocation, ct);
            if (await book.Periods.AnyAsync(p => p.Status == PeriodStatus.Closed, ct))
                throw new ApiException(StatusCodes.Status409Conflict, "PERIOD_SETTINGS_LOCKED", "已有關帳月份",
                    "已經有月份關帳，不能再修改啟用月份或會計年度起始月。如確需修改，請系統管理員先把所有月份反關帳。");
        }

        var company = await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Companies.FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
            if (entity.SandboxOf is not null) throw CompanyGuard.SandboxReadOnly();
            if (entity.Version != expectedVersion) throw ApiErrors.VersionConflict();

            var before = CompanyDto.From(entity);
            Apply(entity, input);
            entity.UpdatedAt = clock.GetUtcNow();
            entity.UpdatedBy = principal.UserId();
            entity.Version++;
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "company", cid.ToString(), before, CompanyDto.From(entity), companyId: cid, userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, company.Version);
        return Results.Ok(CompanyDto.From(company));
    }

    internal static void Apply(Company c, CompanyInput input)
    {
        c.Name = input.Name!.Trim();
        c.ShortName = input.ShortName!.Trim();
        c.TaxId = Validator.Clean(input.TaxId);
        c.TaxRegNo = Validator.Clean(input.TaxRegNo);
        c.OrgType = input.OrgType!.Value;
        c.VatType = input.VatType!.Value;
        c.OwnerName = Validator.Clean(input.OwnerName);
        c.Phone = Validator.Clean(input.Phone);
        c.Address = Validator.Clean(input.Address);
        c.FiscalStartMonth = input.FiscalStartMonth ?? 1;
        c.StartPeriod = input.StartPeriod!.Trim();
        if (input.EnforceSeparationOfDuties is { } sod) c.EnforceSeparationOfDuties = sod;
    }

    internal static void Validate(CompanyInput input)
    {
        var v = new Validator()
            .Required(input.Name, "name", "公司名稱", 100)
            .Required(input.ShortName, "shortName", "簡稱", 20)
            .Optional(input.OwnerName, "ownerName", "負責人", 100)
            .Optional(input.Phone, "phone", "電話", 30)
            .Optional(input.Address, "address", "營業地址", 200)
            .Check(input.OrgType is not null, "orgType", "請選擇組織型態。")
            .Check(input.VatType is not null, "vatType", "請選擇營業稅類型。")
            .Check(input.FiscalStartMonth is null or >= 1 and <= 12, "fiscalStartMonth", "會計年度起始月必須是 1 到 12。");

        var taxId = Validator.Clean(input.TaxId);
        if (taxId is null)
        {
            v.Check(input.OrgType is not (OrgType.Company or OrgType.Firm), "taxId", "公司與商號必須輸入統一編號。");
        }
        else if (!taxId.All(char.IsAsciiDigit))
        {
            v.Add("taxId", "統一編號只能輸入數字。");
        }
        else if (taxId.Length != 8)
        {
            // Wording from 05-ui-spec.md 用語與格式.
            v.Add("taxId", taxId.Length < 8 ? $"統一編號應為 8 碼數字，目前只有 {taxId.Length} 碼" : $"統一編號應為 8 碼數字，目前有 {taxId.Length} 碼");
        }
        else
        {
            v.Check(TaxIdValidator.IsValid(taxId), "taxId", "統一編號檢查碼不正確，請對照營業登記資料重新輸入。");
        }

        var taxRegNo = Validator.Clean(input.TaxRegNo);
        v.Check(taxRegNo is null || (taxRegNo.Length == 9 && taxRegNo.All(char.IsAsciiDigit)), "taxRegNo", "稅籍編號必須是 9 位數字。");

        var period = Validator.Clean(input.StartPeriod);
        v.Check(period is not null && DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            "startPeriod", "請以 YYYY-MM 格式輸入啟用月份，例如 2026-01。");

        v.ThrowIfInvalid();
    }
}

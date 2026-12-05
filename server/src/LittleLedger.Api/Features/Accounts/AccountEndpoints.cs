using System.Security.Claims;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Accounts;

public sealed record AccountDto(
    Guid Id, string Code, string Name, AccountCategory Category, Guid? ParentId, bool IsPostable, Side NormalSide, bool IsActive, int Version)
{
    public static AccountDto From(Account a) => new(a.Id, a.Code, a.Name, a.Category, a.ParentId, a.IsPostable, a.NormalSide, a.IsActive, a.Version);
}

public sealed record CreateAccountInput(
    string? Code, string? Name, AccountCategory? Category, Guid? ParentId, bool? IsPostable, Side? NormalSide);

public sealed record UpdateAccountInput(string? Code, string? Name, bool? IsPostable, Side? NormalSide, bool? IsActive);

public sealed record ImportTemplateInput(ChartTemplate? Template);

public sealed record ImportTemplateResult(ChartTemplate Template, int Imported);

/// <summary>
/// 會計科目 in the company's book. Reading needs gl.view (anyone entering or reviewing entries),
/// changes need gl.update (04-api.md). Accounts are never deleted: deactivate instead.
/// </summary>
public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/companies/{cid:guid}/accounts").WithTags("Accounts");
        group.MapGet("/", ListAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        group.MapPost("/", CreateAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Update);
        group.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Update);
        group.MapPost("/import-template", ImportTemplateAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Update);
        return app;
    }

    internal static async Task<CompanyDbContext> OpenBookAsync(Guid cid, SystemDbContext db, CompanyBooks books, CancellationToken ct, bool forWrite = false)
    {
        if (forWrite) await Companies.CompanyGuard.EnsureWritableAsync(db, cid, ct);
        var location = await db.Companies.AsNoTracking().Where(c => c.Id == cid).Select(c => c.DbLocation).FirstOrDefaultAsync(ct)
                       ?? throw ApiErrors.NotFound("公司");
        return await books.OpenAsync(cid, location, ct);
    }

    /// <summary>?postable=true for entry pickers (active detail accounts only); ?includeInactive=true for maintenance.</summary>
    private static async Task<IResult> ListAsync(
        Guid cid, SystemDbContext db, CompanyBooks books, CancellationToken ct, bool postable = false, bool includeInactive = false)
    {
        await using var book = await OpenBookAsync(cid, db, books, ct);
        var query = book.Accounts.AsNoTracking();
        if (postable) query = query.Where(a => a.IsPostable && a.IsActive);
        else if (!includeInactive) query = query.Where(a => a.IsActive);
        var accounts = await query.OrderBy(a => a.Code).ToListAsync(ct);
        return Results.Ok(accounts.Select(AccountDto.From));
    }

    private static async Task<IResult> CreateAsync(
        Guid cid, CreateAccountInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var code = input.Code?.Trim();
        var name = input.Name?.Trim();
        new Validator()
            .Check(AccountRules.IsValidCode(code), "code", $"科目代號必須是 1 到 {AccountRules.MaxCodeLength} 位數字。")
            .Required(name, "name", "科目名稱", AccountRules.MaxNameLength)
            .Check(input.ParentId is not null || input.Category is not null, "category", "最上層科目請選擇類別（資產、負債、權益、收入、費用）。")
            .ThrowIfInvalid();

        await using var book = await OpenBookAsync(cid, db, books, ct, forWrite: true);
        var account = await InBothTransactionsAsync(db, book, async () =>
        {
            var v = new Validator();
            var category = input.Category;
            if (input.ParentId is { } parentId)
            {
                var parent = await book.Accounts.FirstOrDefaultAsync(a => a.Id == parentId, ct);
                if (parent is null) v.Add("parentId", "找不到上層科目，請重新選擇。");
                else
                {
                    v.Check(!parent.IsPostable, "parentId", $"「{parent.Code} {parent.Name}」是明細科目，不能在底下再建科目。請改選統制科目。");
                    v.Check(input.Category is null || input.Category == parent.Category, "category", "子科目的類別必須與上層科目相同。");
                    category = parent.Category;
                }
            }
            await CheckUniqueAsync(book, v, code!, name!, input.IsPostable ?? true, exceptId: null, ct);
            v.ThrowIfInvalid();

            var now = clock.GetUtcNow();
            var entity = new Account
            {
                Id = Guid.CreateVersion7(),
                Code = code!,
                Name = name!,
                Category = category!.Value,
                ParentId = input.ParentId,
                IsPostable = input.IsPostable ?? true,
                NormalSide = input.NormalSide ?? AccountRules.NormalSideFor(category.Value),
                IsActive = true,
                CreatedAt = now,
                CreatedBy = principal.UserId(),
                UpdatedAt = now,
                UpdatedBy = principal.UserId(),
            };
            book.Accounts.Add(entity);
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "account", entity.Id.ToString(), null, AccountDto.From(entity), companyId: cid, userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, account.Version);
        return Results.Created($"/api/v1/companies/{cid}/accounts/{account.Id}", AccountDto.From(account));
    }

    private static async Task<IResult> UpdateAsync(
        Guid cid, Guid id, UpdateAccountInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expectedVersion = Versioning.RequireIfMatch(request);
        var code = input.Code?.Trim();
        var name = input.Name?.Trim();
        new Validator()
            .Check(AccountRules.IsValidCode(code), "code", $"科目代號必須是 1 到 {AccountRules.MaxCodeLength} 位數字。")
            .Required(name, "name", "科目名稱", AccountRules.MaxNameLength)
            .ThrowIfInvalid();

        await using var book = await OpenBookAsync(cid, db, books, ct, forWrite: true);
        var account = await InBothTransactionsAsync(db, book, async () =>
        {
            var entity = await book.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw ApiErrors.NotFound("科目");
            if (entity.Version != expectedVersion) throw ApiErrors.VersionConflict();

            var isPostable = input.IsPostable ?? entity.IsPostable;
            var isActive = input.IsActive ?? entity.IsActive;
            var v = new Validator();
            if (isPostable && !entity.IsPostable)
                v.Check(!await book.Accounts.AnyAsync(a => a.ParentId == id, ct), "isPostable", "這個科目底下還有子科目，不能改成明細科目。");
            if (!isActive && entity.IsActive)
                v.Check(!await book.Accounts.AnyAsync(a => a.ParentId == id && a.IsActive, ct), "isActive", "請先停用底下的子科目，再停用這個統制科目。");
            if (isActive && !entity.IsActive && entity.ParentId is { } parentId)
                v.Check(await book.Accounts.AnyAsync(a => a.Id == parentId && a.IsActive, ct), "isActive", "上層科目已停用，請先啟用上層科目。");
            await CheckUniqueAsync(book, v, code!, name!, isPostable, exceptId: id, ct);
            v.ThrowIfInvalid();

            var before = AccountDto.From(entity);
            entity.Code = code!;
            entity.Name = name!;
            entity.IsPostable = isPostable;
            entity.NormalSide = input.NormalSide ?? entity.NormalSide;
            entity.IsActive = isActive;
            entity.UpdatedAt = clock.GetUtcNow();
            entity.UpdatedBy = principal.UserId();
            entity.Version++;
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "account", id.ToString(), before, AccountDto.From(entity), companyId: cid, userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, account.Version);
        return Results.Ok(AccountDto.From(account));
    }

    /// <summary>Setup wizard step 5: load a default chart into an empty book.</summary>
    private static async Task<IResult> ImportTemplateAsync(
        Guid cid, ImportTemplateInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, CancellationToken ct)
    {
        new Validator().Check(input.Template is not null, "template", "請選擇科目範本（company 或 freelancer）。").ThrowIfInvalid();
        var template = input.Template!.Value;

        await using var book = await OpenBookAsync(cid, db, books, ct, forWrite: true);
        var count = await InBothTransactionsAsync(db, book, async () =>
        {
            if (await book.Accounts.AnyAsync(ct))
                throw new ApiException(StatusCodes.Status409Conflict, "ACCOUNTS_NOT_EMPTY", "已經有會計科目",
                    "科目範本只能套用在還沒有任何科目的帳套。如需調整，請直接新增或修改科目。");

            var now = clock.GetUtcNow();
            var ids = new Dictionary<string, Guid>();
            foreach (var t in ChartTemplates.Get(template))
            {
                var id = Guid.CreateVersion7();
                ids[t.Code] = id;
                book.Accounts.Add(new Account
                {
                    Id = id,
                    Code = t.Code,
                    Name = t.Name,
                    Category = t.Category,
                    ParentId = t.ParentCode is null ? null : ids[t.ParentCode],
                    IsPostable = t.IsPostable,
                    NormalSide = t.NormalSide,
                    IsActive = true,
                    CreatedAt = now,
                    CreatedBy = principal.UserId(),
                    UpdatedAt = now,
                    UpdatedBy = principal.UserId(),
                });
            }
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("import_template", "accounts", null, null,
                new { template = SnakeCase.Of(template), count = ids.Count }, companyId: cid, userId: principal.UserId(), ct: ct);
            return ids.Count;
        }, ct);

        return Results.Ok(new ImportTemplateResult(template, count));
    }

    /// <summary>Codes are unique; active detail-account names are unique (quick entry finds accounts by name).</summary>
    private static async Task CheckUniqueAsync(CompanyDbContext book, Validator v, string code, string name, bool isPostable, Guid? exceptId, CancellationToken ct)
    {
        if (await book.Accounts.AnyAsync(a => a.Code == code && a.Id != exceptId, ct))
            v.Add("code", $"科目代號 {code} 已被使用，請換一個。");
        if (isPostable && await book.Accounts.AnyAsync(a => a.Name == name && a.IsPostable && a.IsActive && a.Id != exceptId, ct))
            v.Add("name", $"已有名為「{name}」的明細科目，請換一個名稱。");
    }

    /// <summary>
    /// System database first, then the book (fixed order, no deadlocks). The audit entry is
    /// written in the system transaction before the book commits, so a failed audit undoes the change.
    /// </summary>
    private static Task<T> InBothTransactionsAsync<T>(SystemDbContext db, CompanyDbContext book, Func<Task<T>> work, CancellationToken ct) =>
        db.InWriteTransactionAsync(() => book.InWriteTransactionAsync(work, ct), ct);
}

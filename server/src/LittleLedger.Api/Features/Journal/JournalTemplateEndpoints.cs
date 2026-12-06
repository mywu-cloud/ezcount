using System.Security.Claims;
using LittleLedger.Api.Features.Accounts;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Journal;

public sealed record JournalTemplateLineInputDto(Guid? AccountId, decimal? Debit, decimal? Credit, string? Memo = null);

public sealed record JournalTemplateInput(string? Name, EntryType? EntryType, string? Memo, IReadOnlyList<JournalTemplateLineInputDto>? Lines);

public sealed record JournalTemplateLineDto(short LineNo, Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Memo);

public sealed record JournalTemplateDto(Guid Id, string Name, EntryType EntryType, string Memo, int Version, IReadOnlyList<JournalTemplateLineDto> Lines);

/// <summary>
/// 常用分錄範本 (B2): shared per company, used only to fill the entry form. Templates never
/// count toward the trial and do not touch the ledger.
/// </summary>
public static class JournalTemplateEndpoints
{
    public static IEndpointRouteBuilder MapJournalTemplateEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/journal-templates").WithTags("JournalTemplates");
        g.MapGet("/", ListAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Create);
        g.MapDelete("/{id:guid}", DeleteAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Create);
        return app;
    }

    private static async Task<IResult> ListAsync(Guid cid, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct);
        var templates = await book.JournalTemplates.AsNoTracking().Include(t => t.Lines).OrderBy(t => t.Name).ToListAsync(ct);
        var accounts = await book.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
        return Results.Ok(templates.Select(t => ToDto(t, accounts)));
    }

    private static async Task<IResult> CreateAsync(
        Guid cid, JournalTemplateInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var v = new Validator()
            .Check(input.EntryType is not null, "entryType", "請選擇傳票類別（收入、支出或轉帳）。")
            .Optional(input.Memo, "memo", "摘要", JournalEngine.MaxMemoLength)
            .Check(input.Lines is not null, "lines", "請提供分錄。");
        var lines = new List<TemplateLineInput>();
        for (var i = 0; i < (input.Lines?.Count ?? 0); i++)
        {
            var l = input.Lines![i];
            if (l.AccountId is null) v.Add($"lines[{i}].accountId", $"第 {i + 1} 列請選擇科目。");
            lines.Add(new TemplateLineInput(l.AccountId ?? Guid.Empty, l.Debit ?? 0, l.Credit ?? 0, Validator.Clean(l.Memo)));
        }
        v.ThrowIfInvalid();
        var name = Validator.Clean(input.Name) ?? "";
        var userId = principal.RequiredUserId();

        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var (template, accounts) = await BookTransactions.RunAsync(db, book, async () =>
        {
            var ids = lines.Select(l => l.AccountId).Distinct().ToList();
            var accounts = await book.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            JournalTemplateRules.Validate(name, input.EntryType!.Value, lines, accounts.ToDictionary(a => a.Key, a => (IAccountInfo)a.Value));
            if (await book.JournalTemplates.AnyAsync(t => t.Name == name, ct))
                throw new ApiException(StatusCodes.Status409Conflict, "TEMPLATE_NAME_TAKEN", "範本名稱重複",
                    $"已經有名為「{name}」的範本，請換一個名稱，或先刪除舊範本。");
            if (await book.JournalTemplates.CountAsync(ct) >= JournalTemplateRules.MaxTemplates)
                throw new ApiException(StatusCodes.Status409Conflict, "TOO_MANY_TEMPLATES", "範本數量已達上限",
                    $"每家公司最多 {JournalTemplateRules.MaxTemplates} 個範本，請先刪除不用的範本。");
            var now = clock.GetUtcNow();
            var id = Guid.CreateVersion7();
            var t = new JournalTemplate
            {
                Id = id, Name = name, EntryType = input.EntryType.Value, Memo = Validator.Clean(input.Memo) ?? "",
                CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId,
                Lines = lines.Select((l, i) => new JournalTemplateLine
                {
                    Id = Guid.CreateVersion7(), TemplateId = id, LineNo = (short)(i + 1), AccountId = l.AccountId,
                    Debit = l.Debit, Credit = l.Credit, Memo = l.Memo,
                }).ToList(),
            };
            book.JournalTemplates.Add(t);
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "journal_template", id.ToString(), null, ToDto(t, accounts), companyId: cid, userId: userId, ct: ct);
            return (t, accounts);
        }, ct);
        Versioning.SetETag(response, template.Version);
        return Results.Created($"/api/v1/companies/{cid}/journal-templates/{template.Id}", ToDto(template, accounts));
    }

    private static async Task<IResult> DeleteAsync(
        Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit, HttpRequest request, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        var userId = principal.RequiredUserId();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        await BookTransactions.RunAsync(db, book, async () =>
        {
            var t = await book.JournalTemplates.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiErrors.NotFound("範本");
            if (t.Version != expected) throw ApiErrors.VersionConflict();
            var accounts = await book.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
            var before = ToDto(t, accounts);
            book.JournalTemplates.Remove(t);
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("delete", "journal_template", id.ToString(), before, null, companyId: cid, userId: userId, ct: ct);
            return true;
        }, ct);
        return Results.NoContent();
    }

    /// <summary>Always two decimals on the wire ("0.00"), also for amounts stored as 0.</summary>
    private static decimal WithCents(decimal amount) => amount + 0.00m;

    private static JournalTemplateDto ToDto(JournalTemplate t, IReadOnlyDictionary<Guid, Account> accounts) =>
        new(t.Id, t.Name, t.EntryType, t.Memo, t.Version, t.Lines.OrderBy(l => l.LineNo).Select(l =>
        {
            var a = accounts.GetValueOrDefault(l.AccountId);
            return new JournalTemplateLineDto(l.LineNo, l.AccountId, a?.Code ?? "", a?.Name ?? "", WithCents(l.Debit), WithCents(l.Credit), l.Memo);
        }).ToList());
}

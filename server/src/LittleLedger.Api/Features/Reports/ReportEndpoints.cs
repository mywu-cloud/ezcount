using System.Security.Claims;
using LittleLedger.Api.Features.Periods;
using LittleLedger.Api.Features.Receivables;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Reports;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using static LittleLedger.Api.Features.Journal.JournalEntryEndpoints;

namespace LittleLedger.Api.Features.Reports;

/// <summary>
/// 報表 (B8, 04-api.md): <c>GET /companies/{cid}/reports/{name}?from&amp;to&amp;compare&amp;dept&amp;format</c>.
/// Builders are in <see cref="ReportBuilder"/>; this endpoint only loads accounts and posted lines
/// (no sums in SQL) and renders the one <see cref="ReportDocument"/> as JSON, PDF or Excel.
/// JSON needs report.view; PDF and Excel also report.export and are written to the audit log.
/// </summary>
public static class ReportEndpoints
{
    public static readonly IReadOnlyDictionary<string, ReportName> Names = new Dictionary<string, ReportName>
    {
        ["trial-balance"] = ReportName.TrialBalance,
        ["balance-sheet"] = ReportName.BalanceSheet,
        ["income-statement"] = ReportName.IncomeStatement,
        ["general-ledger"] = ReportName.GeneralLedger,
        ["subsidiary-ledger"] = ReportName.SubsidiaryLedger,
        ["ar-aging"] = ReportName.ArAging,
    };

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/companies/{cid:guid}/reports/{name}", GetAsync).WithTags("Reports")
            .RequirePermission(Modules.Report, PermissionAction.View);
        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid cid, string name, DateOnly? from, DateOnly? to, string? compare, Guid? dept, string? format, Guid? accountId, Guid? partnerId,
        bool? includeZero, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, PermissionService permissions, AuditWriter audit,
        IEditionProvider editions,
        TimeProvider clock, CancellationToken ct)
    {
        var v = new Validator();
        v.Check(Names.ContainsKey(name), "name", $"沒有這張報表。可用的報表：{string.Join("、", Names.Keys)}。");
        var mode = CompareMode.None;
        v.Check(compare is null or "none" || SnakeCase.TryParse<CompareMode>(compare, out mode), "compare", "比較期間請用 previous_period（上期）或 previous_year（去年同期）。");
        var output = (format ?? "json").ToLowerInvariant();
        v.Check(output is "json" or "pdf" or "xlsx", "format", "格式請用 json、pdf 或 xlsx。");
        v.Check(from is null || to is null || from <= to, "to", "結束日期不可早於開始日期。");
        v.ThrowIfInvalid();
        var report = Names[name];

        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var userId = ctx.UserId;
        if (output != "json") await permissions.EnsureAsync(userId, Modules.Report, PermissionAction.Export, cid, ct);
        var end = to ?? PeriodEndpoints.Today(clock);
        var start = from ?? PeriodRules.FiscalYearStart(YearMonth.Of(end), ctx.Company.FiscalStartMonth);
        var options = new ReportOptions(start, end, mode, includeZero ?? false, accountId, partnerId);
        var company = ctx.Company.Name;

        ReportDocument document;
        if (report == ReportName.ArAging)
        {
            document = ReportBuilder.ArAging(company, end, await ReceiptEndpoints.AgingRowsAsync(ctx, end, ct));
        }
        else
        {
            var accounts = await ctx.Book.Accounts.AsNoTracking()
                .Select(a => new ReportAccount(a.Id, a.Code, a.Name, a.Category, a.ParentId, a.IsPostable, a.NormalSide)).ToListAsync(ct);
            if (accountId is { } aid && accounts.All(a => a.Id != aid))
                throw new ApiException(StatusCodes.Status422UnprocessableEntity, "ACCOUNT_NOT_FOUND", "找不到科目", "請從清單重新選擇科目。");
            var lines = await LoadLinesAsync(ctx, end, dept, ct);
            document = report switch
            {
                ReportName.TrialBalance => ReportBuilder.TrialBalance(company, accounts, lines, options),
                ReportName.BalanceSheet => ReportBuilder.BalanceSheet(company, accounts, lines, options),
                ReportName.IncomeStatement => ReportBuilder.IncomeStatement(company, accounts, lines, options),
                ReportName.GeneralLedger => ReportBuilder.GeneralLedger(company, accounts, lines, options),
                _ => ReportBuilder.SubsidiaryLedger(company, accounts, lines, options),
            };
        }

        if (output == "json") return Results.Ok(document);

        var now = clock.GetUtcNow();
        if (output == "pdf" && !ReportPdf.HasChineseFont)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "REPORT_FONT_MISSING", "找不到中文字型",
                "這台電腦沒有可用的繁體中文字型（微軟正黑體、蘋方或 Noto Sans CJK TC），無法產生 PDF。請安裝其中一種字型，或改用匯出 Excel。");
        var bytes = output == "pdf"
            ? ReportPdf.Render(document, TimeZoneInfo.ConvertTime(now, Core.Backup.BackupPolicy.Taipei),
                await editions.GetCurrentEditionAsync(ct) == Edition.Trial ? ReportPdf.TrialWatermark : null)
            : ReportExcel.Render(document);
        await db.InWriteTransactionAsync(async () =>
        {
            await audit.AppendAsync("export", "report", name, null,
                new { format = output, from = start, to = end, compare = mode, dept, accountId, partnerId, bytes = bytes.Length },
                companyId: cid, userId: userId, ct: ct);
            return 0;
        }, ct);
        var fileName = $"{document.Title}-{Compact(start)}-{Compact(end)}.{output}";
        return Results.File(bytes, output == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    private static string Compact(DateOnly d) => $"{d.Year - 1911:000}{d.Month:00}{d.Day:00}";

    /// <summary>
    /// Posted lines up to <paramref name="to"/>. A user limited to some departments sees only entries
    /// with no line outside them (the same rule as the 傳票 list); <paramref name="dept"/> keeps one department's lines.
    /// </summary>
    internal static async Task<List<LedgerLine>> LoadLinesAsync(Ctx ctx, DateOnly to, Guid? dept, CancellationToken ct)
    {
        var entries = ctx.Book.JournalEntries.AsNoTracking().Where(e => e.Status == EntryStatus.Posted && e.EntryDate <= to);
        if (ctx.DeptScope is { } scope)
        {
            var allowed = scope.ToList();
            entries = entries.Where(e => !e.Lines.Any(l => l.DeptId != null && !allowed.Contains(l.DeptId.Value)));
        }
        var q = from l in ctx.Book.JournalLines.AsNoTracking()
                join e in entries on l.EntryId equals e.Id
                select new { e.Id, e.EntryNo, e.EntryDate, e.EntryType, e.Memo, l.LineNo, l.AccountId, l.PartnerId, l.DeptId, LineMemo = l.Memo, l.Debit, l.Credit };
        if (dept is { } d) q = q.Where(x => x.DeptId == d);
        return (await q.ToListAsync(ct))
            .Select(x => new LedgerLine(x.Id, x.EntryNo, x.EntryDate, x.EntryType, x.Memo, x.LineNo, x.AccountId, x.PartnerId, x.DeptId, x.LineMemo, x.Debit, x.Credit))
            .ToList();
    }
}

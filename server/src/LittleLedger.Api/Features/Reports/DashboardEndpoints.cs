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

public sealed record TodoDto(TodoKind Kind, int Count, decimal? Amount = null, string? Period = null);

public sealed record ReceivableSummaryDto(decimal Total, decimal Overdue, int OverdueCustomers);

public sealed record DashboardDto(
    string Month, DateOnly AsOf, MonthFigures Current, ReceivableSummaryDto Receivables, VatEstimate? Vat,
    IReadOnlyList<MonthFigures> Trend, IReadOnlyList<TodoDto> Todos);

/// <summary>
/// 首頁儀表板 (B9): <c>GET /companies/{cid}/dashboard?month=YYYY-MM</c> (report.view). The figures come
/// from the same posted lines and rules as the reports (<see cref="DashboardBuilder"/>), so 本月收入 − 本月支出
/// equals the 綜合損益表's 本期淨利 and 應收未收 the 帳齡表's 合計. The trial card uses /trial-status.
/// </summary>
public static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/companies/{cid:guid}/dashboard", GetAsync).WithTags("Reports")
            .RequirePermission(Modules.Report, PermissionAction.View);
        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid cid, string? month, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, TimeProvider clock, CancellationToken ct)
    {
        var today = PeriodEndpoints.Today(clock);
        var target = YearMonth.Of(today);
        if (month is not null && !YearMonth.TryParse(month, out target))
            throw new ApiException(StatusCodes.Status400BadRequest, "INVALID_PERIOD", "月份格式不正確", "月份請用 YYYY-MM，例如 2026-11。");
        // For a past month the figures are as of its last day; for this month, as of today.
        var asOf = target.LastDay < today ? target.LastDay : today;

        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var accounts = await ctx.Book.Accounts.AsNoTracking()
            .Select(a => new ReportAccount(a.Id, a.Code, a.Name, a.Category, a.ParentId, a.IsPostable, a.NormalSide)).ToListAsync(ct);
        var lines = await ReportEndpoints.LoadLinesAsync(ctx, target.LastDay, dept: null, ct);
        var aging = await ReceiptEndpoints.AgingRowsAsync(ctx, asOf, ct);
        var overdueRows = aging.Where(r => r.Buckets.Skip(1).Sum() > 0).ToList();
        var receivables = new ReceivableSummaryDto(
            aging.Sum(r => r.Buckets.Sum()) + 0.00m, overdueRows.Sum(r => r.Buckets.Skip(1).Sum()) + 0.00m, overdueRows.Count);

        return Results.Ok(new DashboardDto(
            target.ToString(), asOf,
            DashboardBuilder.Month(accounts, lines, target),
            receivables,
            DashboardBuilder.Vat(accounts, lines, asOf, ctx.Company.VatType),
            DashboardBuilder.Trend(accounts, lines, target),
            await TodosAsync(ctx, receivables, overdueRows.Count, today, ct)));
    }

    private static async Task<IReadOnlyList<TodoDto>> TodosAsync(Ctx ctx, ReceivableSummaryDto receivables, int overdueCustomers, DateOnly today, CancellationToken ct)
    {
        var book = ctx.Book;
        var entries = await book.JournalEntries.AsNoTracking()
            .Where(e => e.Status == EntryStatus.Draft || e.Status == EntryStatus.Pending)
            .Select(e => new { e.Status, Approved = e.ApprovedBy != null }).ToListAsync(ct);
        // Documents without an entry yet (收款單 before posting); the others are counted through their entry.
        var documents = await book.Documents.AsNoTracking()
            .Where(d => d.EntryId == null && (d.Status == EntryStatus.Draft || d.Status == EntryStatus.Pending))
            .Select(d => new { d.Status, Approved = d.ApprovedBy != null }).ToListAsync(ct);
        var all = entries.Select(e => (e.Status, e.Approved)).Concat(documents.Select(d => (d.Status, d.Approved))).ToList();

        var todos = new List<TodoDto>();
        void Add(TodoKind kind, int count, decimal? amount = null, string? period = null)
        {
            if (count > 0) todos.Add(new TodoDto(kind, count, amount, period));
        }
        Add(TodoKind.ToApprove, all.Count(x => x.Status == EntryStatus.Pending && !x.Approved));
        Add(TodoKind.ToPost, all.Count(x => x.Status == EntryStatus.Pending && x.Approved));
        Add(TodoKind.Drafts, all.Count(x => x.Status == EntryStatus.Draft));
        Add(TodoKind.ReceivablesOverdue, overdueCustomers, receivables.Overdue);
        Add(TodoKind.StatementLinesUnmatched, await book.BankStatementLines.CountAsync(l => l.MatchedDocumentId == null, ct));

        if (YearMonth.TryParse(ctx.Company.StartPeriod, out var start))
        {
            var closed = (await book.Periods.AsNoTracking().Where(p => p.Status == PeriodStatus.Closed).Select(p => new { p.Year, p.Month }).ToListAsync(ct))
                .Select(p => new YearMonth(p.Year, p.Month)).ToHashSet();
            var open = PeriodRules.Months(start, today).Where(m => !closed.Contains(m)).ToList();
            if (open.Count > 0) Add(TodoKind.PeriodsOpen, open.Count, period: open.Min().ToString());
        }
        return todos;
    }
}

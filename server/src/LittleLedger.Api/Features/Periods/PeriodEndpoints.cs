using System.Security.Claims;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Realtime;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Backup;
using LittleLedger.Core.Domain;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using static LittleLedger.Api.Features.Journal.JournalEntryEndpoints;

namespace LittleLedger.Api.Features.Periods;

public sealed record ReopenInput(string? Reason);

public sealed record PeriodDto(
    string Period, PeriodStatus Status, bool IsFiscalYearEnd,
    DateTimeOffset? ClosedAt, string? ClosedByName,
    DateTimeOffset? ReopenedAt, string? ReopenedByName, string? ReopenReason,
    Guid? ClosingEntryId, string? ClosingEntryNo,
    int UnpostedEntries, int UnpostedDocuments);

public sealed record PeriodListDto(string StartPeriod, int FiscalStartMonth, IReadOnlyList<PeriodDto> Periods);

/// <summary>
/// 月結與關帳 (B7, 04-api.md 科目與期間). Closing a month makes every write dated in it fail with
/// 409 PERIOD_CLOSED (JournalEngine.EnsurePeriodOpen, called by every write path). Months close in
/// order and reopen in reverse; closing a fiscal year end also books the 年結結轉 entry, which is
/// voided on reopen. Close needs gl.post; reopen only the 系統管理員 (system.update).
/// </summary>
public static class PeriodEndpoints
{
    public const string SourceType = "period";

    public static IEndpointRouteBuilder MapPeriodEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/periods").WithTags("Periods");
        g.MapGet("/", ListAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        g.MapPost("/{ym}/close", CloseAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Post);
        g.MapPost("/{ym}/reopen", ReopenAsync).RequirePermission(Modules.System, PermissionAction.Update);
        return app;
    }

    internal static DateOnly Today(TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), BackupPolicy.Taipei).DateTime);

    private static YearMonth ParseMonth(string ym) =>
        YearMonth.TryParse(ym, out var m) ? m
            : throw new ApiException(StatusCodes.Status400BadRequest, "INVALID_PERIOD", "月份格式不正確", "月份請用 YYYY-MM，例如 2026-11。");

    private static YearMonth Start(Ctx ctx) =>
        YearMonth.TryParse(ctx.Company.StartPeriod, out var s) ? s : throw new InvalidOperationException("Company start period is invalid.");

    private static async Task<HashSet<YearMonth>> ClosedAsync(Ctx ctx, CancellationToken ct) =>
        (await ctx.Book.Periods.AsNoTracking().Where(p => p.Status == PeriodStatus.Closed).Select(p => new { p.Year, p.Month }).ToListAsync(ct))
        .Select(p => new YearMonth(p.Year, p.Month)).ToHashSet();

    // ---------- list ----------

    private static async Task<IResult> ListAsync(Guid cid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, TimeProvider clock, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var start = Start(ctx);
        var rows = await ctx.Book.Periods.AsNoTracking().ToListAsync(ct);
        var months = PeriodRules.Months(start, Today(clock)).ToList();
        // Keep any recorded month (e.g. closed before the start month was moved) in the list too.
        foreach (var p in rows.Select(p => new YearMonth(p.Year, p.Month)).Where(m => !months.Contains(m))) months.Add(p);
        months.Sort();
        months.Reverse();

        var unpostedEntries = (await ctx.Book.JournalEntries.AsNoTracking()
                .Where(e => e.Status == EntryStatus.Draft || e.Status == EntryStatus.Pending).Select(e => e.EntryDate).ToListAsync(ct))
            .GroupBy(YearMonth.Of).ToDictionary(g => g.Key, g => g.Count());
        var unpostedDocs = (await ctx.Book.Documents.AsNoTracking()
                .Where(d => d.Status == EntryStatus.Draft || d.Status == EntryStatus.Pending).Select(d => d.DocDate).ToListAsync(ct))
            .GroupBy(YearMonth.Of).ToDictionary(g => g.Key, g => g.Count());
        var entryIds = rows.Where(p => p.ClosingEntryId is not null).Select(p => p.ClosingEntryId!.Value).ToList();
        var entryNos = await ctx.Book.JournalEntries.AsNoTracking().Where(e => entryIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.EntryNo, ct);
        var userIds = rows.SelectMany(p => new[] { p.ClosedBy, p.ReopenedBy }).Where(u => u is not null).Select(u => u!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

        var list = months.Select(m =>
        {
            var p = rows.FirstOrDefault(r => r.Year == m.Year && r.Month == m.Month);
            return new PeriodDto(
                m.ToString(), p?.Status ?? PeriodStatus.Open, PeriodRules.IsFiscalYearEnd(m, ctx.Company.FiscalStartMonth),
                p?.Status == PeriodStatus.Closed ? p.ClosedAt : null,
                p?.Status == PeriodStatus.Closed && p.ClosedBy is { } cb ? names.GetValueOrDefault(cb) : null,
                p?.ReopenedAt, p?.ReopenedBy is { } rb ? names.GetValueOrDefault(rb) : null, p?.ReopenReason,
                p?.Status == PeriodStatus.Closed ? p.ClosingEntryId : null,
                p?.Status == PeriodStatus.Closed && p.ClosingEntryId is { } eid ? entryNos.GetValueOrDefault(eid) : null,
                unpostedEntries.GetValueOrDefault(m), unpostedDocs.GetValueOrDefault(m));
        }).ToList();
        return Results.Ok(new PeriodListDto(ctx.Company.StartPeriod, ctx.Company.FiscalStartMonth, list));
    }

    // ---------- close ----------

    private static async Task<IResult> CloseAsync(
        Guid cid, string ym, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit, Notifier notifier,
        TimeProvider clock, CancellationToken ct)
    {
        var target = ParseMonth(ym);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        // Closing locks the month for everyone, so a user limited to some departments may not do it.
        if (ctx.DeptScope is not null)
            throw new ApiException(StatusCodes.Status403Forbidden, "FORBIDDEN", "超出資料範圍", "關帳會影響全公司，只有資料範圍為「全部部門」的使用者可以關帳。");
        var name = await DisplayNameAsync(db, ctx.UserId, ct);
        var start = Start(ctx);
        var today = Today(clock);

        // Check what can be checked before telling everyone to save their work.
        PeriodRules.EnsureCanClose(target, start, today, await ClosedAsync(ctx, ct));
        await notifier.PeriodAsync(cid, NotifyEvents.PeriodClosing, new PeriodEvent(target.ToString(), ctx.UserId, name));

        var period = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            PeriodRules.EnsureCanClose(target, start, today, await ClosedAsync(ctx, ct));
            var from = target.FirstDay;
            var to = target.LastDay;
            var entries = await ctx.Book.JournalEntries.CountAsync(e => e.EntryDate >= from && e.EntryDate <= to &&
                (e.Status == EntryStatus.Draft || e.Status == EntryStatus.Pending), ct);
            var docs = await ctx.Book.Documents.CountAsync(d => d.DocDate >= from && d.DocDate <= to &&
                (d.Status == EntryStatus.Draft || d.Status == EntryStatus.Pending), ct);
            PeriodRules.EnsureNothingUnposted(target, entries, docs);

            var now = clock.GetUtcNow();
            var p = await ctx.Book.Periods.FirstOrDefaultAsync(x => x.Year == target.Year && x.Month == target.Month, ct);
            if (p is null)
            {
                p = new Period { Id = Guid.CreateVersion7(), Year = target.Year, Month = target.Month };
                ctx.Book.Periods.Add(p);
            }
            var before = Snapshot(p);
            p.Status = PeriodStatus.Closed;
            p.ClosedBy = ctx.UserId;
            p.ClosedAt = now;
            p.ClosingEntryId = null;

            JournalEntry? closing = null;
            if (PeriodRules.IsFiscalYearEnd(target, ctx.Company.FiscalStartMonth))
            {
                closing = await YearEndEntryAsync(ctx, target, p.Id, now, ct);
                if (closing is not null)
                {
                    ctx.Book.JournalEntries.Add(closing);
                    p.ClosingEntryId = closing.Id;
                }
            }
            await ctx.Book.SaveChangesAsync(ct);
            if (closing is not null)
                await audit.AppendAsync("post", "journal_entry", closing.Id.ToString(), null,
                    new { closing.EntryNo, closing.EntryType, closing.EntryDate, closing.SourceType, closing.SourceId, Lines = closing.Lines.Count },
                    companyId: cid, userId: ctx.UserId, ct: ct);
            await audit.AppendAsync("close", "period", target.ToString(), before, Snapshot(p), companyId: cid, userId: ctx.UserId, ct: ct);
            return p;
        }, ct);

        await notifier.PeriodAsync(cid, NotifyEvents.PeriodClosed, new PeriodEvent(target.ToString(), ctx.UserId, name));
        return Results.Ok(await OneAsync(ctx, db, period, target, ct));
    }

    /// <summary>年結結轉: bring the fiscal year's 收入／費用 accounts to zero against 累積盈虧. Null if there is nothing to close.</summary>
    private static async Task<JournalEntry?> YearEndEntryAsync(Ctx ctx, YearMonth target, Guid periodId, DateTimeOffset now, CancellationToken ct)
    {
        var fyStart = PeriodRules.FiscalYearStart(target, ctx.Company.FiscalStartMonth);
        var fyEnd = target.LastDay;
        var accounts = await ctx.Book.Accounts.AsNoTracking().ToListAsync(ct);
        var pl = accounts.Where(a => a.Category is AccountCategory.Revenue or AccountCategory.Expense).Select(a => a.Id).ToHashSet();
        // Amounts are summed here, not in SQL: SQLite keeps decimals as text.
        var lines = await (from l in ctx.Book.JournalLines.AsNoTracking()
                           join e in ctx.Book.JournalEntries.AsNoTracking() on l.EntryId equals e.Id
                           where e.Status == EntryStatus.Posted && e.EntryType != EntryType.Closing && e.EntryDate >= fyStart && e.EntryDate <= fyEnd
                           select new { l.AccountId, l.Debit, l.Credit }).ToListAsync(ct);
        var byId = accounts.ToDictionary(a => a.Id);
        var balances = lines.Where(l => pl.Contains(l.AccountId))
            .Select(l => new AccountBalance(l.AccountId, byId[l.AccountId].Category, l.Debit, l.Credit));
        var retained = accounts.FirstOrDefault(a => a.Name == PeriodRules.RetainedEarningsAccountName && a.IsPostable && a.IsActive)
                       ?? throw new ApiException(StatusCodes.Status422UnprocessableEntity, "CLOSING_ACCOUNT_MISSING", "找不到「累積盈虧」科目",
                           "年度最後一個月關帳時，系統要把收入與費用結轉到「累積盈虧」。請到「會計科目」新增或啟用明細科目「累積盈虧」後再關帳。");
        var closingLines = PeriodRules.ClosingLines(balances, retained.Id);
        if (closingLines.Count == 0) return null;
        // Accounts closed out here may have been deactivated since; the balance must still go to zero,
        // so only the balance rule is applied (the lines come from posted entries, not from input).
        JournalEngine.EnsureBalanced(closingLines);

        var entryId = Guid.CreateVersion7();
        var entry = new JournalEntry
        {
            Id = entryId, EntryDate = fyEnd, EntryType = EntryType.Closing, Status = EntryStatus.Posted,
            Memo = PeriodRules.EntryMemo(fyStart, target), SourceType = SourceType, SourceId = periodId, CountsTowardTrial = false,
            SubmittedBy = ctx.UserId, SubmittedAt = now, ApprovedBy = ctx.UserId, ApprovedAt = now,
            CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
            Lines = closingLines.Select((l, i) => new JournalLine
            {
                Id = Guid.CreateVersion7(), EntryId = entryId, LineNo = (short)(i + 1), AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, Memo = l.Memo,
            }).ToList(),
        };
        await AssignNumberAsync(ctx, entry, now, ct);
        return entry;
    }

    // ---------- reopen ----------

    private static async Task<IResult> ReopenAsync(
        Guid cid, string ym, ReopenInput? input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, CancellationToken ct)
    {
        var target = ParseMonth(ym);
        var reason = Validator.Clean(input?.Reason);
        new Validator()
            .Check(reason is not null, "reason", "請輸入反關帳原因，例如「補登 11 月漏記的發票」。")
            .Check(reason is null || reason.Length <= PeriodRules.MaxReasonLength, "reason", $"反關帳原因最多 {PeriodRules.MaxReasonLength} 字。")
            .ThrowIfInvalid();
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var name = await DisplayNameAsync(db, ctx.UserId, ct);

        var period = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            PeriodRules.EnsureCanReopen(target, await ClosedAsync(ctx, ct));
            var p = await ctx.Book.Periods.FirstAsync(x => x.Year == target.Year && x.Month == target.Month, ct);
            var before = Snapshot(p);
            var now = clock.GetUtcNow();
            if (p.ClosingEntryId is { } entryId)
            {
                // Posted data is never deleted (CLAUDE.md rule 4): the 年結 entry is voided, keeping its number.
                var e = await ctx.Book.JournalEntries.FirstOrDefaultAsync(x => x.Id == entryId, ct);
                if (e is not null && e.Status == EntryStatus.Posted)
                {
                    e.Status = JournalEngine.Transition(e.Status, EntryAction.Void);
                    e.VoidedBy = ctx.UserId;
                    e.VoidedAt = now;
                    e.VoidReason = $"反關帳 {target.Roc}：{reason}";
                    e.UpdatedAt = now;
                    e.UpdatedBy = ctx.UserId;
                    e.Version++;
                    await audit.AppendAsync("void", "journal_entry", e.Id.ToString(), null, new { e.EntryNo, e.Status, e.VoidReason },
                        companyId: cid, userId: ctx.UserId, ct: ct);
                }
            }
            p.Status = PeriodStatus.Open;
            p.ClosingEntryId = null;
            p.ReopenedBy = ctx.UserId;
            p.ReopenedAt = now;
            p.ReopenReason = reason;
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("reopen", "period", target.ToString(), before, Snapshot(p), companyId: cid, userId: ctx.UserId, ct: ct);
            return p;
        }, ct);

        await notifier.PeriodAsync(cid, NotifyEvents.PeriodReopened, new PeriodEvent(target.ToString(), ctx.UserId, name));
        return Results.Ok(await OneAsync(ctx, db, period, target, ct));
    }

    // ---------- helpers ----------

    private static object Snapshot(Period p) => new { p.Status, p.ClosedBy, p.ClosedAt, p.ClosingEntryId, p.ReopenedBy, p.ReopenedAt, p.ReopenReason };

    private static async Task<PeriodDto> OneAsync(Ctx ctx, SystemDbContext db, Period p, YearMonth m, CancellationToken ct)
    {
        string? Name(Guid? id) => id is null ? null : db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.DisplayName).FirstOrDefault();
        var entryNo = p.ClosingEntryId is { } eid
            ? await ctx.Book.JournalEntries.AsNoTracking().Where(e => e.Id == eid).Select(e => e.EntryNo).FirstOrDefaultAsync(ct)
            : null;
        var closed = p.Status == PeriodStatus.Closed;
        return new PeriodDto(m.ToString(), p.Status, PeriodRules.IsFiscalYearEnd(m, ctx.Company.FiscalStartMonth),
            closed ? p.ClosedAt : null, closed ? Name(p.ClosedBy) : null, p.ReopenedAt, Name(p.ReopenedBy), p.ReopenReason,
            closed ? p.ClosingEntryId : null, entryNo, 0, 0);
    }

    private static async Task<string> DisplayNameAsync(SystemDbContext db, Guid userId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "其他使用者";
}

using System.Security.Claims;
using LittleLedger.Api.Features.Accounts;
using LittleLedger.Api.Features.Companies;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Realtime;
using LittleLedger.Core.Trial;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Journal;

/// <summary>
/// 傳票 (04-api.md). Every change runs through JournalEngine inside the book transaction:
/// line rules, balance (before submit/approve/post), period checks, numbering on posting.
/// Flow: draft → submit → pending → approve → post → posted → void.
/// </summary>
public static class JournalEntryEndpoints
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    public static IEndpointRouteBuilder MapJournalEntryEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/journal-entries").WithTags("JournalEntries");
        g.MapGet("/", ListAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        g.MapGet("/{id:guid}", GetAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Create);
        g.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Update);
        g.MapDelete("/{id:guid}", DeleteAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Delete);
        g.MapPost("/{id:guid}/submit", SubmitAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Create);
        g.MapPost("/{id:guid}/return", ReturnAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Approve);
        g.MapPost("/{id:guid}/approve", ApproveAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Approve);
        g.MapPost("/{id:guid}/post", PostAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Post);
        g.MapPost("/{id:guid}/void", VoidAsync).RequirePermission(Modules.GeneralLedger, PermissionAction.Post);
        return app;
    }

    // ---------- context ----------

    /// <summary>Everything a request needs: the company, the open book and the caller's data scope.</summary>
    internal sealed class Ctx(Company company, CompanyDbContext book, UserCompanyRole role, Guid userId) : IAsyncDisposable
    {
        public Company Company { get; } = company;
        public CompanyDbContext Book { get; } = book;
        public UserCompanyRole Role { get; } = role;
        public Guid UserId { get; } = userId;
        public IReadOnlyCollection<Guid>? DeptScope { get; } = Users.Scope.Read(role.DeptScope);

        public ValueTask DisposeAsync() => Book.DisposeAsync();
    }

    internal static async Task<Ctx> OpenAsync(Guid cid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, bool forWrite, CancellationToken ct)
    {
        var company = forWrite
            ? await CompanyGuard.EnsureWritableAsync(db, cid, ct)
            : await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        var userId = principal.RequiredUserId();
        var role = await db.UserCompanyRoles.AsNoTracking().FirstAsync(r => r.UserId == userId && r.CompanyId == cid, ct);
        var book = await books.OpenAsync(cid, company.DbLocation, ct);
        return new Ctx(company, book, role, userId);
    }

    internal static async Task<JournalEntry> LoadAsync(Ctx ctx, Guid id, CancellationToken ct)
    {
        var entry = await ctx.Book.JournalEntries.Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == id, ct)
                    ?? throw ApiErrors.NotFound("傳票");
        EnsureInScope(ctx, entry.Lines.Select(l => l.DeptId));
        return entry;
    }

    private static void EnsureInScope(Ctx ctx, IEnumerable<Guid?> deptIds)
    {
        foreach (var dept in deptIds)
        {
            var denial = AccessPolicy.CheckScope(ctx.DeptScope, dept);
            if (denial != AccessDenial.None)
                throw new ApiException(StatusCodes.Status403Forbidden, "FORBIDDEN", "超出資料範圍", AccessPolicy.Explain(denial));
        }
    }

    internal static async Task EnsurePeriodOpenAsync(Ctx ctx, DateOnly date, CancellationToken ct)
    {
        var closed = await ctx.Book.Periods.AsNoTracking().Where(p => p.Status == PeriodStatus.Closed)
            .Select(p => new { p.Year, p.Month }).ToListAsync(ct);
        JournalEngine.EnsurePeriodOpen(date, ctx.Company.StartPeriod, (y, m) => closed.Any(p => p.Year == y && p.Month == m));
    }

    private static async Task<Dictionary<Guid, Account>> AccountsForAsync(Ctx ctx, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await ctx.Book.Accounts.AsNoTracking().Where(a => list.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
    }

    private static async Task<JournalEntryDto> DtoAsync(Ctx ctx, JournalEntry e, CancellationToken ct) =>
        JournalEntryDto.From(e, await AccountsForAsync(ctx, e.Lines.Select(l => l.AccountId), ct));

    private static IResult Ok(HttpResponse response, JournalEntryDto dto)
    {
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    // ---------- input ----------

    private static (DateOnly Date, EntryType Type, string Memo, List<JournalLineInput> Lines) Parse(JournalEntryInput input)
    {
        var v = new Validator()
            .Check(input.EntryDate is not null, "entryDate", "請輸入傳票日期。")
            .Check(input.EntryType is not null, "entryType", "請選擇傳票類別（收入、支出、轉帳或期初）。")
            .Optional(input.Memo, "memo", "摘要", JournalEngine.MaxMemoLength)
            .Check(input.Lines is not null, "lines", "請輸入分錄。");
        var lines = new List<JournalLineInput>();
        for (var i = 0; i < (input.Lines?.Count ?? 0); i++)
        {
            var l = input.Lines![i];
            if (l.AccountId is null) v.Add($"lines[{i}].accountId", $"第 {i + 1} 列請選擇科目。");
            lines.Add(new JournalLineInput(l.AccountId ?? Guid.Empty, l.Debit ?? 0, l.Credit ?? 0, Validator.Clean(l.Memo), l.DeptId, l.ProjectId, l.PartnerId));
        }
        v.ThrowIfInvalid();
        JournalEngine.EnsureManualType(input.EntryType!.Value);
        return (input.EntryDate!.Value, input.EntryType.Value, Validator.Clean(input.Memo) ?? "", lines);
    }

    internal static async Task ValidateLinesAsync(Ctx ctx, IReadOnlyList<JournalLineInput> lines, CancellationToken ct)
    {
        var accounts = await AccountsForAsync(ctx, lines.Select(l => l.AccountId), ct);
        JournalEngine.ValidateLines(lines, accounts.ToDictionary(a => a.Key, a => (IAccountInfo)a.Value));
        EnsureInScope(ctx, lines.Select(l => l.DeptId));
        // 往來對象 (B4): must exist and be active; receivables are tracked by it.
        var partnerIds = lines.Where(l => l.PartnerId is not null).Select(l => l.PartnerId!.Value).Distinct().ToList();
        if (partnerIds.Count > 0)
        {
            var active = await ctx.Book.Partners.AsNoTracking().Where(p => partnerIds.Contains(p.Id) && p.IsActive).Select(p => p.Id).ToListAsync(ct);
            var missing = lines.Select((l, i) => (l, i)).FirstOrDefault(x => x.l.PartnerId is { } id && !active.Contains(id));
            if (missing.l is not null)
                throw new ApiException(StatusCodes.Status422UnprocessableEntity, "INVALID_PARTNER", "往來對象不正確",
                    $"第 {missing.i + 1} 列的往來對象不存在或已停用，請重新選擇。");
        }
    }

    private static List<JournalLine> ToLines(Guid entryId, IReadOnlyList<JournalLineInput> lines) =>
        lines.Select((l, i) => new JournalLine
        {
            Id = Guid.CreateVersion7(), EntryId = entryId, LineNo = (short)(i + 1), AccountId = l.AccountId,
            Debit = l.Debit, Credit = l.Credit, Memo = l.Memo, DeptId = l.DeptId, ProjectId = l.ProjectId, PartnerId = l.PartnerId,
        }).ToList();

    // ---------- reads ----------

    /// <summary>?from&to (dates, inclusive) &status, newest first; entries with lines outside the caller's departments are hidden.</summary>
    private static async Task<IResult> ListAsync(
        Guid cid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, CancellationToken ct,
        DateOnly? from = null, DateOnly? to = null, string? status = null, int? limit = null)
    {
        EntryStatus? statusFilter = null;
        if (status is not null)
        {
            if (!SnakeCase.TryParse<EntryStatus>(status, out var parsed))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["status"] = ["狀態請用 draft、pending、posted 或 void。"] });
            statusFilter = parsed;
        }
        new Validator()
            .Check(limit is null or >= 1 and <= MaxLimit, "limit", $"每頁筆數需介於 1 到 {MaxLimit}。")
            .Check(from is null || to is null || from <= to, "to", "結束日期不可早於開始日期。")
            .ThrowIfInvalid();
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var q = ctx.Book.JournalEntries.AsNoTracking().Include(e => e.Lines).AsQueryable();
        if (from is not null) q = q.Where(e => e.EntryDate >= from);
        if (to is not null) q = q.Where(e => e.EntryDate <= to);
        if (statusFilter is not null) q = q.Where(e => e.Status == statusFilter);
        if (ctx.DeptScope is { } scope)
        {
            var allowed = scope.ToList();
            q = q.Where(e => !e.Lines.Any(l => l.DeptId != null && !allowed.Contains(l.DeptId.Value)));
        }
        var entries = await q.OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.CreatedAt).Take(limit ?? DefaultLimit).ToListAsync(ct);
        return Results.Ok(entries.Select(e => JournalEntryDto.From(e, null)));
    }

    private static async Task<IResult> GetAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, HttpResponse response, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var entry = await LoadAsync(ctx, id, ct);
        return Ok(response, await DtoAsync(ctx, entry, ct));
    }

    // ---------- writes ----------

    private static async Task<IResult> CreateAsync(
        Guid cid, JournalEntryInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var (date, type, memo, lines) = Parse(input);
        var edition = await editions.GetCurrentEditionAsync(ct);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var entry = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            // 04-api.md: the trial check runs first, counted inside this (BEGIN IMMEDIATE) transaction.
            if (JournalEngine.CountsTowardTrial(type)) TrialGuard.EnsureCanCreate(edition, await TrialCounter.CountAsync(ctx.Book, ct));
            await EnsurePeriodOpenAsync(ctx, date, ct);
            await ValidateLinesAsync(ctx, lines, ct);
            var now = clock.GetUtcNow();
            var id = Guid.CreateVersion7();
            var e = new JournalEntry
            {
                Id = id, EntryDate = date, EntryType = type, Memo = memo, Status = EntryStatus.Draft,
                CountsTowardTrial = JournalEngine.CountsTowardTrial(type),
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
                Lines = ToLines(id, lines),
            };
            ctx.Book.JournalEntries.Add(e);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "journal_entry", id.ToString(), null, await DtoAsync(ctx, e, ct), companyId: cid, userId: ctx.UserId, ct: ct);
            return e;
        }, ct);
        var dto = await DtoAsync(ctx, entry, ct);
        if (entry.CountsTowardTrial) await NotifyTrialAsync(ctx, edition, notifier, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Created($"/api/v1/companies/{cid}/journal-entries/{entry.Id}", dto);
    }

    private static async Task<IResult> UpdateAsync(
        Guid cid, Guid id, JournalEntryInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, TimeProvider clock, HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        var (date, type, memo, lines) = Parse(input);
        var edition = await editions.GetCurrentEditionAsync(ct);
        var countChanged = false;
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var entry = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var e = await LoadAsync(ctx, id, ct);
            if (e.Version != expected) throw ApiErrors.VersionConflict();
            JournalEngine.Transition(e.Status, EntryAction.Update);
            // Turning an opening entry into a counted one uses a trial slot.
            countChanged = e.CountsTowardTrial != JournalEngine.CountsTowardTrial(type);
            if (!e.CountsTowardTrial && JournalEngine.CountsTowardTrial(type))
                TrialGuard.EnsureCanCreate(edition, await TrialCounter.CountAsync(ctx.Book, ct));
            await EnsurePeriodOpenAsync(ctx, e.EntryDate, ct);
            await EnsurePeriodOpenAsync(ctx, date, ct);
            await ValidateLinesAsync(ctx, lines, ct);
            var before = await DtoAsync(ctx, e, ct);

            ctx.Book.JournalLines.RemoveRange(e.Lines);
            await ctx.Book.SaveChangesAsync(ct);
            e.EntryDate = date;
            e.EntryType = type;
            e.Memo = memo;
            e.CountsTowardTrial = JournalEngine.CountsTowardTrial(type);
            // Client-generated keys: add explicitly, or EF treats the new lines as existing rows.
            var newLines = ToLines(id, lines);
            ctx.Book.JournalLines.AddRange(newLines);
            e.Lines = newLines;
            Touch(e, ctx, clock);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "journal_entry", id.ToString(), before, await DtoAsync(ctx, e, ct), companyId: cid, userId: ctx.UserId, ct: ct);
            return e;
        }, ct);
        if (countChanged) await NotifyTrialAsync(ctx, edition, notifier, ct);
        return Ok(response, await DtoAsync(ctx, entry, ct));
    }

    /// <summary>Drafts only; deleting a draft releases its trial slot (01-product-and-trial.md).</summary>
    private static async Task<IResult> DeleteAsync(
        Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, HttpRequest request, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var counted = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var e = await LoadAsync(ctx, id, ct);
            if (e.Version != expected) throw ApiErrors.VersionConflict();
            JournalEngine.Transition(e.Status, EntryAction.Delete);
            await EnsurePeriodOpenAsync(ctx, e.EntryDate, ct);
            var before = await DtoAsync(ctx, e, ct);
            ctx.Book.JournalEntries.Remove(e);
            await ctx.Book.SaveChangesAsync(ct);
            await Attachments.AttachmentStore.RemoveAllAsync(ctx.Book, Attachments.AttachmentStore.JournalEntryEntity, e.Id, ct);
            await audit.AppendAsync("delete", "journal_entry", id.ToString(), before, null, companyId: cid, userId: ctx.UserId, ct: ct);
            return e.CountsTowardTrial;
        }, ct);
        if (counted) await NotifyTrialAsync(ctx, await editions.GetCurrentEditionAsync(ct), notifier, ct);
        return Results.NoContent();
    }

    private static Task<IResult> SubmitAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, clock, response, "submit", ct, (ctx, e, now) =>
        {
            e.Status = JournalEngine.Transition(e.Status, EntryAction.Submit);
            JournalEngine.EnsureBalanced(e.Lines.Select(JournalEntryDto.ToInput).ToList());
            e.SubmittedBy = ctx.UserId;
            e.SubmittedAt = now;
            return Task.CompletedTask;
        });

    private static Task<IResult> ReturnAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, clock, response, "return", ct, (ctx, e, now) =>
        {
            EnsureNotFromDocument(e);
            e.Status = JournalEngine.Transition(e.Status, EntryAction.Return, e.ApprovedBy is not null);
            e.SubmittedBy = null;
            e.SubmittedAt = null;
            e.ApprovedBy = null;
            e.ApprovedAt = null;
            return Task.CompletedTask;
        });

    private static Task<IResult> ApproveAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, clock, response, "approve", ct, (ctx, e, now) =>
        {
            JournalEngine.Transition(e.Status, EntryAction.Approve, e.ApprovedBy is not null);
            var totals = JournalEngine.EnsureBalanced(e.Lines.Select(JournalEntryDto.ToInput).ToList());
            var denial = AccessPolicy.CheckApproval(totals.Debit, ctx.Role.ApproveLimit, e.CreatedBy ?? Guid.Empty, ctx.UserId,
                ctx.Company.EnforceSeparationOfDuties);
            if (denial != AccessDenial.None)
                throw new ApiException(StatusCodes.Status403Forbidden, "FORBIDDEN", "不能審核這張傳票", AccessPolicy.Explain(denial));
            e.ApprovedBy = ctx.UserId;
            e.ApprovedAt = now;
            return Task.CompletedTask;
        });

    private static Task<IResult> PostAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, clock, response, "post", ct, async (ctx, e, now) =>
        {
            e.Status = JournalEngine.Transition(e.Status, EntryAction.Post, e.ApprovedBy is not null);
            JournalEngine.EnsureBalanced(e.Lines.Select(JournalEntryDto.ToInput).ToList());
            // Accounts may have been deactivated since the draft was saved.
            await ValidateLinesAsync(ctx, e.Lines.Select(JournalEntryDto.ToInput).ToList(), ct);
            await AssignNumberAsync(ctx, e, now, ct);
        });

    /// <summary>Takes the next entry number of the month and marks the entry as posted by the caller.</summary>
    internal static async Task AssignNumberAsync(Ctx ctx, JournalEntry e, DateTimeOffset now, CancellationToken ct)
    {
        var prefix = JournalEngine.EntryNumberPrefix(e.EntryDate);
        var last = await ctx.Book.JournalEntries.Where(x => x.EntryNo != null && x.EntryNo.StartsWith(prefix))
            .MaxAsync(x => x.EntryNo, ct);
        e.EntryNo = JournalEngine.NextEntryNumber(e.EntryDate, last);
        e.PostedBy = ctx.UserId;
        e.PostedAt = now;
    }

    /// <summary>
    /// Entries generated from a document (簡易記帳) are changed through the document: returning
    /// one to draft would let its lines drift from the document.
    /// </summary>
    private static void EnsureNotFromDocument(JournalEntry e)
    {
        if (e.SourceType is not null)
            throw new ApiException(StatusCodes.Status409Conflict, "ENTRY_FROM_DOCUMENT", "這張傳票由單據產生",
                "這張傳票由簡易記帳產生，不能退回修改。金額或科目有誤時，請到「收支記帳」刪除（尚未過帳）或作廢（已過帳）那筆記錄後重新記一筆。");
    }

    /// <summary>Posted entries are never deleted (CLAUDE.md rule 4): voiding keeps the row and its number.</summary>
    private static async Task<IResult> VoidAsync(Guid cid, Guid id, VoidInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        AuditWriter audit, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var reason = Validator.Clean(input.Reason);
        new Validator().Required(reason, "reason", "作廢原因", 200).ThrowIfInvalid();
        return await ActAsync(cid, id, principal, db, books, audit, clock, response, "void", ct, (ctx, e, now) =>
        {
            e.Status = JournalEngine.Transition(e.Status, EntryAction.Void);
            e.VoidedBy = ctx.UserId;
            e.VoidedAt = now;
            e.VoidReason = reason;
            return Task.CompletedTask;
        });
    }

    /// <summary>A workflow action: load, check the period, apply, bump the version, audit — in one transaction.</summary>
    private static async Task<IResult> ActAsync(
        Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit, TimeProvider clock,
        HttpResponse response, string action, CancellationToken ct, Func<Ctx, JournalEntry, DateTimeOffset, Task> apply)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var entry = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var e = await LoadAsync(ctx, id, ct);
            await EnsurePeriodOpenAsync(ctx, e.EntryDate, ct);
            var before = new { e.Status, e.EntryNo, e.ApprovedBy, e.Version };
            var now = clock.GetUtcNow();
            await apply(ctx, e, now);
            Touch(e, ctx, clock);
            // A document's status follows the entry it generated (approve, post or void from 傳票).
            if (e.SourceType is not null)
            {
                var doc = await ctx.Book.Documents.FirstOrDefaultAsync(d => d.EntryId == e.Id, ct);
                if (doc is not null && doc.Status != e.Status)
                {
                    doc.Status = e.Status;
                    doc.Version++;
                    doc.UpdatedAt = now;
                    doc.UpdatedBy = ctx.UserId;
                }
            }
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync(action, "journal_entry", id.ToString(), before,
                new { e.Status, e.EntryNo, e.ApprovedBy, e.VoidReason, e.Version }, companyId: cid, userId: ctx.UserId, ct: ct);
            return e;
        }, ct);
        return Ok(response, await DtoAsync(ctx, entry, ct));
    }

    internal static async Task NotifyTrialAsync(Ctx ctx, Edition edition, Notifier notifier, CancellationToken ct) =>
        await notifier.TrialUpdatedAsync(ctx.Company.Id, TrialGuard.Status(edition, await TrialCounter.CountAsync(ctx.Book, ct)));

    private static void Touch(JournalEntry e, Ctx ctx, TimeProvider clock)
    {
        e.UpdatedAt = clock.GetUtcNow();
        e.UpdatedBy = ctx.UserId;
        e.Version++;
    }
}

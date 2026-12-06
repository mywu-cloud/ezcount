using System.Security.Claims;
using LittleLedger.Api.Features.Banking;
using LittleLedger.Api.Features.Journal;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Realtime;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Core.Reports;
using LittleLedger.Core.Trial;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using static LittleLedger.Api.Features.Journal.JournalEntryEndpoints;

namespace LittleLedger.Api.Features.Receivables;

public sealed record AllocationInputDto(Guid? LineId, decimal? Amount);

public sealed record ReceiptInput(
    Guid? PartnerId, DateOnly? Date, PaymentMethod? PaymentMethod, string? Note, IReadOnlyList<AllocationInputDto>? Allocations,
    Guid? BankAccountId = null, Guid? StatementLineId = null);

public sealed record OpenItemDto(
    Guid LineId, Guid EntryId, string? EntryNo, DateOnly EntryDate, DateOnly DueDate, string Memo, Guid PartnerId, string PartnerName,
    Guid AccountId, string AccountCode, string AccountName, decimal Original, decimal Settled, decimal Open);

public sealed record AllocationDto(
    short LineNo, Guid LineId, string? EntryNo, DateOnly EntryDate, string Memo, string AccountCode, string AccountName, decimal Original, decimal Amount);

public sealed record DocumentLockDto(Guid UserId, string DisplayName, DateTimeOffset ExpiresAt);

public sealed record ReceiptDto(
    Guid Id, string DocNo, DateOnly Date, Guid PartnerId, string PartnerName, PaymentMethod PaymentMethod, string? Note,
    EntryStatus Status, decimal Total, Guid? EntryId, string? EntryNo, Guid? BankAccountId, Guid? CreatedBy, Guid? ApprovedBy, string? VoidReason,
    int Version, DocumentLockDto? Lock, IReadOnlyList<AllocationDto> Allocations);

public sealed record AgingRowDto(
    Guid PartnerId, string PartnerName, int PaymentTermsDays, decimal Current, decimal Days1To30, decimal Days31To60,
    decimal Days61To90, decimal Over90, decimal Total);

public sealed record AgingDto(DateOnly AsOf, IReadOnlyList<AgingRowDto> Rows, AgingRowDto Totals);

/// <summary>
/// 應收與收款 (B4): open receivables, the 收款單 (receipt document) that settles them, and the
/// aging analysis. A receipt is 1 trial record; the journal entry it generates when posted is not.
/// Drafts are edited under the 單據編輯鎖 (POST/DELETE /lock).
/// </summary>
public static class ReceiptEndpoints
{
    public const string SourceType = "document";

    public static IEndpointRouteBuilder MapReceiptEndpoints(this IEndpointRouteBuilder app)
    {
        var r = app.MapGroup("/api/v1/companies/{cid:guid}/receivables").WithTags("Receivables");
        r.MapGet("/", OpenItemsAsync).RequirePermission(Modules.Sales, PermissionAction.View);
        r.MapGet("/aging", AgingAsync).RequirePermission(Modules.Sales, PermissionAction.View);

        var g = app.MapGroup("/api/v1/companies/{cid:guid}/receipts").WithTags("Receipts");
        g.MapGet("/", ListAsync).RequirePermission(Modules.Sales, PermissionAction.View);
        g.MapGet("/{id:guid}", GetAsync).RequirePermission(Modules.Sales, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.Sales, PermissionAction.Create);
        g.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Modules.Sales, PermissionAction.Update);
        g.MapDelete("/{id:guid}", DeleteAsync).RequirePermission(Modules.Sales, PermissionAction.Delete);
        g.MapPost("/{id:guid}/lock", LockAsync).RequirePermission(Modules.Sales, PermissionAction.Update);
        g.MapDelete("/{id:guid}/lock", UnlockAsync).RequirePermission(Modules.Sales, PermissionAction.Update);
        g.MapPost("/{id:guid}/submit", SubmitAsync).RequirePermission(Modules.Sales, PermissionAction.Create);
        g.MapPost("/{id:guid}/return", ReturnAsync).RequirePermission(Modules.Sales, PermissionAction.Approve);
        g.MapPost("/{id:guid}/approve", ApproveAsync).RequirePermission(Modules.Sales, PermissionAction.Approve);
        g.MapPost("/{id:guid}/post", PostAsync).RequirePermission(Modules.Sales, PermissionAction.Post);
        g.MapPost("/{id:guid}/void", VoidAsync).RequirePermission(Modules.Sales, PermissionAction.Post);
        return app;
    }

    // ---------- receivables ----------

    /// <summary>
    /// Open receivables, optionally for one customer. <paramref name="exceptReceipt"/>: leave that
    /// receipt's own allocations out, so its editor sees what it may settle.
    /// </summary>
    private static async Task<IResult> OpenItemsAsync(Guid cid, Guid? partnerId, Guid? exceptReceipt, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var items = await LoadItemsAsync(ctx.Book, partnerId, exceptDocument: exceptReceipt, asOf: null, ct);
        return Results.Ok(items.Where(i => i.Open > 0).OrderBy(i => i.PartnerName).ThenBy(i => i.EntryDate).ToList());
    }

    /// <summary>
    /// 帳齡分析 as of a date: posted receivables dated on or before it, less receipts posted on or
    /// before it, bucketed by days past the customer's payment terms. Other credits posted to a
    /// receivable account for the customer reduce the balance in the bucket of their own date.
    /// </summary>
    /// <summary>Open receivables per customer split into aging buckets (also the B8 應收帳齡 report).</summary>
    internal static async Task<IReadOnlyList<AgingInputRow>> AgingRowsAsync(Ctx ctx, DateOnly date, CancellationToken ct)
    {
        var items = await LoadItemsAsync(ctx.Book, null, exceptDocument: null, asOf: date, ct);
        var credits = await LoadOtherCreditsAsync(ctx.Book, date, ct);
        var partners = await ctx.Book.Partners.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);

        var rows = new Dictionary<Guid, decimal[]>();
        void Add(Guid partner, DateOnly itemDate, decimal amount)
        {
            if (!rows.TryGetValue(partner, out var b)) rows[partner] = b = new decimal[5];
            var terms = partners.GetValueOrDefault(partner)?.PaymentTermsDays ?? 0;
            b[(int)ReceivableRules.Bucket(itemDate, terms, date)] += amount;
        }
        foreach (var i in items.Where(i => i.Open != 0)) Add(i.PartnerId, i.EntryDate, i.Open);
        foreach (var (partner, creditDate, amount) in credits) Add(partner, creditDate, -amount);
        return rows.Select(r =>
        {
            var p = partners.GetValueOrDefault(r.Key);
            return new AgingInputRow(r.Key, p?.Name ?? "（已刪除的對象）", p?.PaymentTermsDays ?? 0, r.Value);
        }).ToList();
    }

    private static async Task<IResult> AgingAsync(Guid cid, DateOnly? asOf, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        TimeProvider clock, CancellationToken ct)
    {
        var date = asOf ?? DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var rows = await AgingRowsAsync(ctx, date, ct);

        AgingRowDto Row(Guid id, string name, int terms, IReadOnlyList<decimal> b) =>
            new(id, name, terms, Money(b[0]), Money(b[1]), Money(b[2]), Money(b[3]), Money(b[4]), Money(b.Sum()));
        var list = rows.Where(r => r.Buckets.Sum() != 0)
            .Select(r => Row(r.PartnerId, r.PartnerName, r.PaymentTermsDays, r.Buckets))
            .OrderByDescending(r => r.Total).ThenBy(r => r.PartnerName).ToList();
        var totals = new decimal[5];
        foreach (var r in rows) for (var k = 0; k < 5; k++) totals[k] += r.Buckets[k];
        return Results.Ok(new AgingDto(date, list, Row(Guid.Empty, "合計", 0, totals)));
    }

    // ---------- receipts: reads ----------

    private static async Task<IResult> ListAsync(Guid cid, string? status, int? limit, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, TimeProvider clock, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var q = ctx.Book.Documents.AsNoTracking().Include(d => d.Allocations).Where(d => d.DocType == DocumentType.Receipt);
        if (status is not null)
        {
            if (!SnakeCase.TryParse<EntryStatus>(status, out var s))
                throw new ApiException(StatusCodes.Status400BadRequest, "INVALID_QUERY", "查詢條件不正確", "status 只能是 draft、pending、posted 或 void。");
            q = q.Where(d => d.Status == s);
        }
        var docs = await q.OrderByDescending(d => d.DocDate).ThenByDescending(d => d.DocNo).Take(Math.Clamp(limit ?? 100, 1, 500)).ToListAsync(ct);
        var result = new List<ReceiptDto>(docs.Count);
        foreach (var d in docs) result.Add(await DtoAsync(ctx, db, d, clock, ct));
        return Results.Ok(result);
    }

    private static async Task<IResult> GetAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, TimeProvider clock,
        HttpResponse response, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var d = await LoadAsync(ctx.Book, id, ct, tracking: false);
        return Ok(response, await DtoAsync(ctx, db, d, clock, ct));
    }

    // ---------- receipts: create / update / delete ----------

    private static async Task<IResult> CreateAsync(
        Guid cid, ReceiptInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var values = Parse(input);
        var edition = await editions.GetCurrentEditionAsync(ct);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var doc = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            // 04-api.md: the trial check first, counted inside this (BEGIN IMMEDIATE) transaction.
            TrialGuard.EnsureCanCreate(edition, await TrialCounter.CountAsync(ctx.Book, ct));
            await EnsurePeriodOpenAsync(ctx, values.Date, ct);
            await EnsureCustomerAsync(ctx.Book, values.PartnerId, ct);
            var total = await ValidateAllocationsAsync(ctx.Book, values, exceptDocument: null, ct);
            var bank = await BankLinks.ResolveAsync(ctx.Book, values.BankAccountId, values.Method == PaymentMethod.Bank, ct);
            var now = clock.GetUtcNow();
            var id = Guid.CreateVersion7();
            var prefix = DocumentNumbers.Prefix('R', values.Date);
            var last = await ctx.Book.Documents.Where(d => d.DocNo.StartsWith(prefix)).MaxAsync(d => (string?)d.DocNo, ct);
            var d = new Document
            {
                Id = id, DocType = DocumentType.Receipt, DocNo = DocumentNumbers.Next('R', values.Date, last), DocDate = values.Date,
                PartnerId = values.PartnerId, PaymentMethod = values.Method, Note = values.Note, Status = EntryStatus.Draft, BankAccountId = bank?.Id,
                Subtotal = total, Tax = 0m, Total = total, CountsTowardTrial = true,
                // The creator starts editing: they hold the lock.
                LockUserId = ctx.UserId, LockExpiresAt = now + ReceivableRules.LockDuration,
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
            };
            ctx.Book.Documents.Add(d);
            var allocations = ToAllocations(id, values.Allocations);
            ctx.Book.DocumentAllocations.AddRange(allocations);
            d.Allocations = allocations;
            await ctx.Book.SaveChangesAsync(ct);
            // 由對帳單建立 (B5): the receipt takes the statement line it came from.
            await BankLinks.ClaimLineAsync(ctx.Book, values.StatementLineId, bank, total, id, ct);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "document", id.ToString(), null, await DtoAsync(ctx, db, d, clock, ct), companyId: cid, userId: ctx.UserId, ct: ct);
            return d;
        }, ct);
        await NotifyTrialAsync(ctx, edition, notifier, ct);
        var dto = await DtoAsync(ctx, db, doc, clock, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Created($"/api/v1/companies/{cid}/receipts/{doc.Id}", dto);
    }

    private static async Task<IResult> UpdateAsync(
        Guid cid, Guid id, ReceiptInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        var values = Parse(input);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var doc = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            if (d.Version != expected) throw ApiErrors.VersionConflict();
            JournalEngine.Transition(d.Status, EntryAction.Update);
            var now = clock.GetUtcNow();
            await EnsureHoldsLockAsync(db, d, ctx.UserId, now, ct);
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            await EnsurePeriodOpenAsync(ctx, values.Date, ct);
            await EnsureCustomerAsync(ctx.Book, values.PartnerId, ct);
            var total = await ValidateAllocationsAsync(ctx.Book, values, exceptDocument: id, ct);
            var bank = await BankLinks.ResolveAsync(ctx.Book, values.BankAccountId, values.Method == PaymentMethod.Bank, ct);
            var before = await DtoAsync(ctx, db, d, clock, ct);
            // A statement line matched to this receipt no longer fits once the amount or bank changes.
            var matched = await ctx.Book.BankStatementLines.Where(l => l.MatchedDocumentId == id).ToListAsync(ct);
            foreach (var l in matched.Where(l => l.Amount != total || l.BankAccountId != bank?.Id)) l.MatchedDocumentId = null;

            ctx.Book.DocumentAllocations.RemoveRange(d.Allocations);
            await ctx.Book.SaveChangesAsync(ct);
            d.DocDate = values.Date;
            d.PartnerId = values.PartnerId;
            d.PaymentMethod = values.Method;
            d.BankAccountId = bank?.Id;
            d.Note = values.Note;
            d.Subtotal = d.Total = total;
            var allocations = ToAllocations(id, values.Allocations);
            ctx.Book.DocumentAllocations.AddRange(allocations);
            d.Allocations = allocations;
            d.LockExpiresAt = now + ReceivableRules.LockDuration; // saving is activity
            Touch(d, ctx.UserId, now);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "document", id.ToString(), before, await DtoAsync(ctx, db, d, clock, ct), companyId: cid, userId: ctx.UserId, ct: ct);
            return d;
        }, ct);
        await notifier.DocumentAsync(cid, NotifyEvents.DocumentChanged, new DocumentEvent(id, ctx.UserId, null, null));
        return Ok(response, await DtoAsync(ctx, db, doc, clock, ct));
    }

    /// <summary>Drafts only; deleting releases the trial slot (01-product-and-trial.md).</summary>
    private static async Task<IResult> DeleteAsync(
        Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, TimeProvider clock, HttpRequest request, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            if (d.Version != expected) throw ApiErrors.VersionConflict();
            JournalEngine.Transition(d.Status, EntryAction.Delete);
            await EnsureNotLockedByOtherAsync(db, d, ctx.UserId, clock.GetUtcNow(), ct);
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            var before = await DtoAsync(ctx, db, d, clock, ct);
            ctx.Book.Documents.Remove(d);
            await ctx.Book.SaveChangesAsync(ct);
            await Attachments.AttachmentStore.RemoveAllAsync(ctx.Book, Attachments.AttachmentStore.DocumentEntity, d.Id, ct);
            await audit.AppendAsync("delete", "document", id.ToString(), before, null, companyId: cid, userId: ctx.UserId, ct: ct);
            return true;
        }, ct);
        await NotifyTrialAsync(ctx, await editions.GetCurrentEditionAsync(ct), notifier, ct);
        await notifier.DocumentAsync(cid, NotifyEvents.DocumentUnlocked, new DocumentEvent(id, null, null, null));
        return Results.NoContent();
    }

    // ---------- 單據編輯鎖 ----------

    /// <summary>Take or renew the edit lock of a draft; 409 DOCUMENT_LOCKED names who holds it.</summary>
    private static async Task<IResult> LockAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        Notifier notifier, TimeProvider clock, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var (doc, name) = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            if (d.Status != EntryStatus.Draft)
                throw new ApiException(StatusCodes.Status409Conflict, "DOCUMENT_NOT_EDITABLE", "這張單據不能編輯",
                    "只有草稿可以編輯；已送審的單據請先退回草稿。");
            var now = clock.GetUtcNow();
            await EnsureNotLockedByOtherAsync(db, d, ctx.UserId, now, ct);
            d.LockUserId = ctx.UserId;
            d.LockExpiresAt = now + ReceivableRules.LockDuration;
            await ctx.Book.SaveChangesAsync(ct);
            return (d, await DisplayNameAsync(db, ctx.UserId, ct));
        }, ct);
        var dto = new DocumentLockDto(ctx.UserId, name, doc.LockExpiresAt!.Value);
        await notifier.DocumentAsync(cid, NotifyEvents.DocumentLocked, new DocumentEvent(id, ctx.UserId, name, dto.ExpiresAt));
        return Results.Ok(dto);
    }

    /// <summary>Release my lock (closing the editor). Releasing a lock I do not hold changes nothing.</summary>
    private static async Task<IResult> UnlockAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        Notifier notifier, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var released = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            if (d.LockUserId != ctx.UserId) return false;
            d.LockUserId = null;
            d.LockExpiresAt = null;
            await ctx.Book.SaveChangesAsync(ct);
            return true;
        }, ct);
        if (released) await notifier.DocumentAsync(cid, NotifyEvents.DocumentUnlocked, new DocumentEvent(id, ctx.UserId, null, null));
        return Results.NoContent();
    }

    // ---------- workflow ----------

    private static Task<IResult> SubmitAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, notifier, clock, response, "submit", ct, async (ctx, d, now) =>
        {
            await EnsureNotLockedByOtherAsync(db, d, ctx.UserId, now, ct);
            d.Status = JournalEngine.Transition(d.Status, EntryAction.Submit);
            // Allocations may have been taken by another receipt since the draft was saved.
            await ValidateAllocationsAsync(ctx.Book, Values.Of(d), exceptDocument: d.Id, ct);
            d.SubmittedBy = ctx.UserId;
            d.SubmittedAt = now;
            d.LockUserId = null;
            d.LockExpiresAt = null;
        });

    private static Task<IResult> ReturnAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, notifier, clock, response, "return", ct, (ctx, d, now) =>
        {
            d.Status = JournalEngine.Transition(d.Status, EntryAction.Return, d.ApprovedBy is not null);
            d.SubmittedBy = null;
            d.SubmittedAt = null;
            d.ApprovedBy = null;
            d.ApprovedAt = null;
            return Task.CompletedTask;
        });

    private static Task<IResult> ApproveAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, notifier, clock, response, "approve", ct, (ctx, d, now) =>
        {
            JournalEngine.Transition(d.Status, EntryAction.Approve, d.ApprovedBy is not null);
            var denial = AccessPolicy.CheckApproval(d.Total, ctx.Role.ApproveLimit, d.CreatedBy ?? Guid.Empty, ctx.UserId,
                ctx.Company.EnforceSeparationOfDuties);
            if (denial != AccessDenial.None)
                throw new ApiException(StatusCodes.Status403Forbidden, "FORBIDDEN", "不能審核這張收款單", AccessPolicy.Explain(denial));
            d.ApprovedBy = ctx.UserId;
            d.ApprovedAt = now;
            return Task.CompletedTask;
        });

    /// <summary>
    /// 過帳時拋轉傳票: 借 現金／銀行存款，貸 應收帳款 (one credit line per receivable account), both
    /// carrying the customer. The entry is posted at once (the receipt itself was approved) and
    /// does not count toward the trial.
    /// </summary>
    private static Task<IResult> PostAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct) =>
        ActAsync(cid, id, principal, db, books, audit, notifier, clock, response, "post", ct, async (ctx, d, now) =>
        {
            d.Status = JournalEngine.Transition(d.Status, EntryAction.Post, d.ApprovedBy is not null);
            var values = Values.Of(d);
            var total = await ValidateAllocationsAsync(ctx.Book, values, exceptDocument: d.Id, ct);
            var items = (await LoadItemsAsync(ctx.Book, d.PartnerId, d.Id, null, ct)).ToDictionary(i => i.LineId);
            var byName = (await ctx.Book.Accounts.AsNoTracking().Where(a => a.IsPostable && a.IsActive).ToListAsync(ct))
                .GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());
            var moneyName = QuickEntryRules.PaymentAccountName(d.PaymentMethod ?? PaymentMethod.Bank, QuickEntryKind.Income);
            var bank = await BankLinks.ResolveAsync(ctx.Book, d.BankAccountId, d.PaymentMethod == PaymentMethod.Bank, ct);
            var moneyId = BankLinks.Override(moneyName, bank)
                ?? (byName.TryGetValue(moneyName, out var money) ? money.Id
                    : throw new ApiException(StatusCodes.Status422UnprocessableEntity, "RECEIPT_ACCOUNT_MISSING", "找不到收款科目",
                        $"科目表裡沒有啟用中的明細科目「{moneyName}」。請到「會計科目」新增或啟用後再過帳。"));

            var lines = new List<JournalLineInput> { new(moneyId, total, 0m, null, null, null, d.PartnerId) };
            foreach (var group in d.Allocations.GroupBy(a => items[a.JournalLineId].AccountId))
                lines.Add(new JournalLineInput(group.Key, 0m, group.Sum(a => a.Amount), null, null, null, d.PartnerId));
            await ValidateLinesAsync(ctx, lines, ct);
            JournalEngine.EnsureBalanced(lines);

            var partner = await ctx.Book.Partners.AsNoTracking().FirstAsync(p => p.Id == d.PartnerId, ct);
            var entryId = Guid.CreateVersion7();
            var entry = new JournalEntry
            {
                Id = entryId, EntryDate = d.DocDate, EntryType = EntryType.Receipt, Status = EntryStatus.Posted,
                Memo = Truncate($"收款 {partner.Name} {d.DocNo}" + (d.Note is null ? "" : $" {d.Note}")),
                SourceType = SourceType, SourceId = d.Id, CountsTowardTrial = false,
                SubmittedBy = d.SubmittedBy, SubmittedAt = d.SubmittedAt, ApprovedBy = d.ApprovedBy, ApprovedAt = d.ApprovedAt,
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
            };
            await AssignNumberAsync(ctx, entry, now, ct);
            var entryLines = lines.Select((l, i) => new JournalLine
            {
                Id = Guid.CreateVersion7(), EntryId = entryId, LineNo = (short)(i + 1), AccountId = l.AccountId,
                Debit = l.Debit, Credit = l.Credit, PartnerId = l.PartnerId,
            }).ToList();
            ctx.Book.JournalEntries.Add(entry);
            ctx.Book.JournalLines.AddRange(entryLines);
            d.EntryId = entryId;
            d.PostedBy = ctx.UserId;
            d.PostedAt = now;
            await audit.AppendAsync("post", "journal_entry", entryId.ToString(), null,
                new { entry.Status, entry.EntryNo, entry.SourceType, entry.SourceId }, companyId: cid, userId: ctx.UserId, ct: ct);
        });

    /// <summary>Voiding keeps the receipt and its entry number; the receivables become open again.</summary>
    private static async Task<IResult> VoidAsync(Guid cid, Guid id, VoidInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        AuditWriter audit, Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var reason = Validator.Clean(input.Reason);
        new Validator().Required(reason, "reason", "作廢原因", 200).ThrowIfInvalid();
        return await ActAsync(cid, id, principal, db, books, audit, notifier, clock, response, "void", ct, async (ctx, d, now) =>
        {
            d.Status = JournalEngine.Transition(d.Status, EntryAction.Void);
            d.VoidReason = reason;
            var entry = await ctx.Book.JournalEntries.FirstAsync(e => e.Id == d.EntryId, ct);
            await EnsurePeriodOpenAsync(ctx, entry.EntryDate, ct);
            entry.Status = JournalEngine.Transition(entry.Status, EntryAction.Void);
            entry.VoidedBy = ctx.UserId;
            entry.VoidedAt = now;
            entry.VoidReason = reason;
            entry.Version++;
            entry.UpdatedAt = now;
            entry.UpdatedBy = ctx.UserId;
            await audit.AppendAsync("void", "journal_entry", entry.Id.ToString(), new { Status = EntryStatus.Posted, entry.EntryNo },
                new { entry.Status, entry.EntryNo, entry.VoidReason }, companyId: cid, userId: ctx.UserId, ct: ct);
        });
    }

    /// <summary>A workflow action in one transaction: load, check the period, apply, bump the version, audit.</summary>
    private static async Task<IResult> ActAsync(
        Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit, Notifier notifier,
        TimeProvider clock, HttpResponse response, string action, CancellationToken ct, Func<Ctx, Document, DateTimeOffset, Task> apply)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var doc = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            var before = new { d.Status, d.ApprovedBy, d.EntryId, d.Version };
            var now = clock.GetUtcNow();
            await apply(ctx, d, now);
            Touch(d, ctx.UserId, now);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync(action, "document", id.ToString(), before, new { d.Status, d.ApprovedBy, d.EntryId, d.VoidReason, d.Version },
                companyId: cid, userId: ctx.UserId, ct: ct);
            return d;
        }, ct);
        await notifier.DocumentAsync(cid, NotifyEvents.DocumentChanged, new DocumentEvent(id, ctx.UserId, null, null));
        return Ok(response, await DtoAsync(ctx, db, doc, clock, ct));
    }

    // ---------- helpers ----------

    private sealed record Values(Guid PartnerId, DateOnly Date, PaymentMethod Method, string? Note, IReadOnlyList<AllocationInput> Allocations,
        Guid? BankAccountId = null, Guid? StatementLineId = null)
    {
        public static Values Of(Document d) =>
            new(d.PartnerId!.Value, d.DocDate, d.PaymentMethod ?? PaymentMethod.Bank, d.Note,
                d.Allocations.OrderBy(a => a.LineNo).Select(a => new AllocationInput(a.JournalLineId, a.Amount)).ToList(), d.BankAccountId);
    }

    private static Values Parse(ReceiptInput input)
    {
        var v = new Validator()
            .Check(input.PartnerId is not null, "partnerId", "請選擇客戶。")
            .Check(input.Date is not null, "date", "請輸入收款日期，例如 115/12/05。")
            .Check(input.PaymentMethod is not null, "paymentMethod", "請選擇收款方式（現金或銀行存款）。")
            .Check(input.PaymentMethod != PaymentMethod.CreditCard, "paymentMethod", "收款單只接受現金或銀行存款；刷卡收款請在簡易記帳選「收入 → 信用卡」。")
            .Optional(input.Note, "note", "備註", QuickEntryRules.MaxNoteLength)
            .Check(input.Allocations is not null, "allocations", "請選擇要沖銷的應收帳款。");
        var allocations = new List<AllocationInput>();
        for (var i = 0; i < (input.Allocations?.Count ?? 0); i++)
        {
            var a = input.Allocations![i];
            if (a.LineId is null) v.Add($"allocations[{i}].lineId", $"第 {i + 1} 列請選擇應收帳款。");
            if (a.Amount is null) v.Add($"allocations[{i}].amount", $"第 {i + 1} 列請輸入沖銷金額。");
            allocations.Add(new AllocationInput(a.LineId ?? Guid.Empty, a.Amount ?? 0m));
        }
        v.ThrowIfInvalid();
        return new(input.PartnerId!.Value, input.Date!.Value, input.PaymentMethod!.Value, Validator.Clean(input.Note), allocations,
            input.BankAccountId, input.StatementLineId);
    }

    private static List<DocumentAllocation> ToAllocations(Guid docId, IReadOnlyList<AllocationInput> allocations) =>
        allocations.Select((a, i) => new DocumentAllocation
        {
            Id = Guid.CreateVersion7(), DocumentId = docId, LineNo = (short)(i + 1), JournalLineId = a.LineId, Amount = a.Amount,
        }).ToList();

    private static async Task<decimal> ValidateAllocationsAsync(CompanyDbContext book, Values values, Guid? exceptDocument, CancellationToken ct)
    {
        var items = await LoadItemsAsync(book, values.PartnerId, exceptDocument, asOf: null, ct);
        // A receipt cannot settle receivables recorded after it.
        var open = items.Where(i => i.Open > 0 && i.EntryDate <= values.Date)
            .ToDictionary(i => i.LineId, i => new OpenItem(i.LineId, i.Original, i.Settled));
        return ReceivableRules.ValidateAllocations(values.Allocations, open);
    }

    private static async Task EnsureCustomerAsync(CompanyDbContext book, Guid partnerId, CancellationToken ct)
    {
        var p = await book.Partners.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partnerId, ct);
        if (p is null || !p.IsActive || p.Kind == PartnerKind.Vendor)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "INVALID_PARTNER", "客戶不正確",
                p is null ? "找不到這位客戶，請重新選擇。" : !p.IsActive ? $"「{p.Name}」已停用，請先到客戶資料啟用。" : $"「{p.Name}」是廠商，收款單請選擇客戶。");
    }

    /// <summary>
    /// Open receivables: posted debits on receivable accounts that carry a customer, less what
    /// non-void receipts allocate to them (drafts included, so two drafts cannot take the same money).
    /// With <paramref name="asOf"/>: only items and posted receipts dated on or before it (aging).
    /// </summary>
    private static async Task<List<OpenItemDto>> LoadItemsAsync(CompanyDbContext book, Guid? partnerId, Guid? exceptDocument, DateOnly? asOf, CancellationToken ct)
    {
        var accounts = (await book.Accounts.AsNoTracking().ToListAsync(ct))
            .Where(a => ReceivableRules.IsReceivableAccount(a.Name, a.NormalSide)).ToDictionary(a => a.Id);
        var ids = accounts.Keys.ToList();
        var rows = await (from l in book.JournalLines.AsNoTracking()
                          join e in book.JournalEntries.AsNoTracking() on l.EntryId equals e.Id
                          where e.Status == EntryStatus.Posted && ids.Contains(l.AccountId) && l.PartnerId != null
                                && (partnerId == null || l.PartnerId == partnerId)
                          select new { Line = l, e.EntryNo, e.EntryDate, EntryMemo = e.Memo }).ToListAsync(ct);
        rows = rows.Where(r => r.Line.Debit > 0 && (asOf == null || r.EntryDate <= asOf)).ToList();
        var lineIds = rows.Select(r => r.Line.Id).ToList();
        var allocations = await (from a in book.DocumentAllocations.AsNoTracking()
                                 join d in book.Documents.AsNoTracking() on a.DocumentId equals d.Id
                                 where lineIds.Contains(a.JournalLineId) && d.Status != EntryStatus.Void && d.Id != exceptDocument
                                       && (asOf == null || (d.Status == EntryStatus.Posted && d.DocDate <= asOf))
                                 select new { a.JournalLineId, a.Amount }).ToListAsync(ct);
        var settled = allocations.GroupBy(a => a.JournalLineId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        var partnerIds = rows.Select(r => r.Line.PartnerId!.Value).Distinct().ToList();
        var partners = await book.Partners.AsNoTracking().Where(p => partnerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        return rows.Select(r =>
        {
            var a = accounts[r.Line.AccountId];
            var p = partners.GetValueOrDefault(r.Line.PartnerId!.Value);
            var s = settled.GetValueOrDefault(r.Line.Id);
            return new OpenItemDto(r.Line.Id, r.Line.EntryId, r.EntryNo, r.EntryDate, r.EntryDate.AddDays(p?.PaymentTermsDays ?? 0),
                r.Line.Memo ?? r.EntryMemo, r.Line.PartnerId!.Value, p?.Name ?? "（已刪除的對象）", a.Id, a.Code, a.Name,
                Money(r.Line.Debit), Money(s), Money(r.Line.Debit - s));
        }).ToList();
    }

    /// <summary>Credits on receivable accounts for a customer that do not come from receipts (e.g. a manual adjustment).</summary>
    private static async Task<List<(Guid Partner, DateOnly Date, decimal Amount)>> LoadOtherCreditsAsync(CompanyDbContext book, DateOnly asOf, CancellationToken ct)
    {
        var ids = (await book.Accounts.AsNoTracking().ToListAsync(ct))
            .Where(a => ReceivableRules.IsReceivableAccount(a.Name, a.NormalSide)).Select(a => a.Id).ToList();
        var rows = await (from l in book.JournalLines.AsNoTracking()
                          join e in book.JournalEntries.AsNoTracking() on l.EntryId equals e.Id
                          where e.Status == EntryStatus.Posted && ids.Contains(l.AccountId) && l.PartnerId != null && e.EntryDate <= asOf
                                && e.SourceType == null
                          select new { l.PartnerId, e.EntryDate, l.Credit }).ToListAsync(ct);
        return rows.Where(r => r.Credit > 0).Select(r => (r.PartnerId!.Value, r.EntryDate, r.Credit)).ToList();
    }

    internal static async Task<Document> LoadAsync(CompanyDbContext book, Guid id, CancellationToken ct, bool tracking = true)
    {
        var q = book.Documents.Include(d => d.Allocations).Where(d => d.Id == id && d.DocType == DocumentType.Receipt);
        if (!tracking) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(ct) ?? throw ApiErrors.NotFound("收款單");
    }

    private static async Task EnsureNotLockedByOtherAsync(SystemDbContext db, Document d, Guid me, DateTimeOffset now, CancellationToken ct)
    {
        if (ReceivableRules.CanTakeLock(d.LockUserId, d.LockExpiresAt, me, now)) return;
        var name = await DisplayNameAsync(db, d.LockUserId!.Value, ct);
        throw new ApiException(StatusCodes.Status409Conflict, "DOCUMENT_LOCKED", "單據編輯中",
            $"「{name}」正在編輯這張收款單，請稍後再試；對方閒置 15 分鐘後會自動釋放。");
    }

    private static async Task EnsureHoldsLockAsync(SystemDbContext db, Document d, Guid me, DateTimeOffset now, CancellationToken ct)
    {
        await EnsureNotLockedByOtherAsync(db, d, me, now, ct);
        if (!ReceivableRules.HoldsLock(d.LockUserId, d.LockExpiresAt, me, now))
            throw new ApiException(StatusCodes.Status409Conflict, "LOCK_REQUIRED", "請先開始編輯",
                "編輯這張收款單前要先取得編輯鎖（開啟編輯）；可能是閒置超過 15 分鐘被自動釋放，請重新開啟後再儲存。");
    }

    private static async Task<string> DisplayNameAsync(SystemDbContext db, Guid userId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "其他使用者";

    private static void Touch(Document d, Guid userId, DateTimeOffset now)
    {
        d.Version++;
        d.UpdatedAt = now;
        d.UpdatedBy = userId;
    }

    private static string Truncate(string s) => s.Length <= JournalEngine.MaxMemoLength ? s : s[..JournalEngine.MaxMemoLength];

    /// <summary>Two decimals on the wire whatever scale the stored value has.</summary>
    private static decimal Money(decimal amount) => amount + 0.00m;

    private static IResult Ok(HttpResponse response, ReceiptDto dto)
    {
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    private static async Task<ReceiptDto> DtoAsync(Ctx ctx, SystemDbContext db, Document d, TimeProvider clock, CancellationToken ct)
    {
        var book = ctx.Book;
        var partner = d.PartnerId is null ? null : await book.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Id == d.PartnerId, ct);
        var entryNo = d.EntryId is null ? null : await book.JournalEntries.AsNoTracking().Where(e => e.Id == d.EntryId).Select(e => e.EntryNo).FirstOrDefaultAsync(ct);
        var lineIds = d.Allocations.Select(a => a.JournalLineId).ToList();
        var lines = await (from l in book.JournalLines.AsNoTracking()
                           join e in book.JournalEntries.AsNoTracking() on l.EntryId equals e.Id
                           join a in book.Accounts.AsNoTracking() on l.AccountId equals a.Id
                           where lineIds.Contains(l.Id)
                           select new { l.Id, l.Debit, LineMemo = l.Memo, e.EntryNo, e.EntryDate, e.Memo, a.Code, a.Name }).ToDictionaryAsync(x => x.Id, ct);
        var allocations = d.Allocations.OrderBy(a => a.LineNo).Select(a =>
        {
            var l = lines.GetValueOrDefault(a.JournalLineId);
            return new AllocationDto(a.LineNo, a.JournalLineId, l?.EntryNo, l?.EntryDate ?? d.DocDate, l?.LineMemo ?? l?.Memo ?? "",
                l?.Code ?? "", l?.Name ?? "", Money(l?.Debit ?? 0m), Money(a.Amount));
        }).ToList();
        DocumentLockDto? lockDto = null;
        if (d.LockUserId is { } holder && d.LockExpiresAt > clock.GetUtcNow())
            lockDto = new DocumentLockDto(holder, await DisplayNameAsync(db, holder, ct), d.LockExpiresAt.Value);
        return new ReceiptDto(d.Id, d.DocNo, d.DocDate, d.PartnerId ?? Guid.Empty, partner?.Name ?? "", d.PaymentMethod ?? PaymentMethod.Bank,
            d.Note, d.Status, Money(d.Total), d.EntryId, entryNo, d.BankAccountId, d.CreatedBy, d.ApprovedBy, d.VoidReason, d.Version, lockDto, allocations);
    }
}

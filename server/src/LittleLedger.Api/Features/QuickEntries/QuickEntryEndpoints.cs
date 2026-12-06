using System.Security.Claims;
using System.Security.Cryptography;
using LittleLedger.Api.Features.Banking;
using LittleLedger.Api.Features.Journal;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Realtime;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Core.Trial;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using static LittleLedger.Api.Features.Journal.JournalEntryEndpoints;

namespace LittleLedger.Api.Features.QuickEntries;

public sealed record QuickEntryInput(
    QuickEntryKind? Kind, DateOnly? Date, string? CategoryCode, PaymentMethod? PaymentMethod, PaymentMethod? ToPaymentMethod,
    decimal? Amount, string? CounterpartyName, string? Note, bool? HasInvoice, string? InvoiceNo,
    Guid? BankAccountId = null, Guid? StatementLineId = null);

public sealed record QuickEntryLineDto(Side Side, Guid AccountId, string AccountCode, string AccountName, decimal Amount);

public sealed record AttachmentDto(Guid Id, string FileName, string Mime, long Size, DateTimeOffset UploadedAt);

public sealed record QuickEntryDto(
    Guid Id, string DocNo, DateOnly Date, QuickEntryKind Kind, string? CategoryCode, string? CategoryLabel,
    PaymentMethod PaymentMethod, PaymentMethod? ToPaymentMethod, decimal Amount, string? CounterpartyName, string? Note,
    string? InvoiceNo, EntryStatus Status, Guid? EntryId, string? EntryNo, Guid? BankAccountId, int Version,
    IReadOnlyList<QuickEntryLineDto> Lines, IReadOnlyList<AttachmentDto> Attachments);

public sealed record MappedAccountDto(Guid? AccountId, string AccountName, string? AccountCode);

public sealed record QuickEntryCategoryDto(string Code, QuickEntryKind Kind, string Label, MappedAccountDto Account);

public sealed record QuickEntryMethodDto(PaymentMethod Method, string Label, MappedAccountDto Paying, MappedAccountDto Receiving);

public sealed record QuickEntrySetupDto(IReadOnlyList<QuickEntryCategoryDto> Categories, IReadOnlyList<QuickEntryMethodDto> PaymentMethods);

/// <summary>
/// 簡易記帳 (B3, 04-api.md POST /quick-entries): one card creates a quick_entry document and the
/// journal entry behind it, in one transaction. The card counts as 1 trial record; the generated
/// entry does not (01-product-and-trial.md 計數規則 4).
/// </summary>
public static class QuickEntryEndpoints
{
    public const string SourceType = "document";
    public const string AttachmentEntity = "document";
    public const long MaxAttachmentBytes = 10 * 1024 * 1024;
    public const int MaxAttachmentsPerEntry = 5;

    private static readonly Dictionary<string, string> AllowedMimes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpeg"] = "JPEG", ["image/png"] = "PNG", ["image/webp"] = "WebP", ["image/heic"] = "HEIC", ["application/pdf"] = "PDF",
    };

    public static IEndpointRouteBuilder MapQuickEntryEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/quick-entries").WithTags("QuickEntries");
        g.MapGet("/setup", SetupAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapGet("/", ListAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapGet("/{id:guid}", GetAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.Cashbook, PermissionAction.Create);
        g.MapDelete("/{id:guid}", DeleteAsync).RequirePermission(Modules.Cashbook, PermissionAction.Delete);
        g.MapPost("/{id:guid}/void", VoidAsync).RequirePermission(Modules.Cashbook, PermissionAction.Post);
        g.MapPost("/{id:guid}/attachments", UploadAsync).RequirePermission(Modules.Cashbook, PermissionAction.Create);
        g.MapGet("/{id:guid}/attachments/{aid:guid}", DownloadAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        return app;
    }

    // ---------- reads ----------

    /// <summary>The category buttons and payment methods with the accounts they map to in this chart.</summary>
    private static async Task<IResult> SetupAsync(Guid cid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var byName = await PostableByNameAsync(ctx.Book, ct);
        MappedAccountDto Map(string name) =>
            byName.TryGetValue(name, out var a) ? new(a.Id, a.Name, a.Code) : new(null, name, null);
        return Results.Ok(new QuickEntrySetupDto(
            QuickEntryRules.Categories.Select(c => new QuickEntryCategoryDto(c.Code, c.Kind, c.Label, Map(c.AccountName))).ToList(),
            Enum.GetValues<PaymentMethod>().Select(m => new QuickEntryMethodDto(m, QuickEntryRules.MethodLabel(m),
                Map(QuickEntryRules.PaymentAccountName(m, QuickEntryKind.Expense)),
                Map(QuickEntryRules.PaymentAccountName(m, QuickEntryKind.Income)))).ToList()));
    }

    private static async Task<IResult> ListAsync(Guid cid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, int? limit, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var docs = await ctx.Book.Documents.AsNoTracking().Where(d => d.DocType == DocumentType.QuickEntry)
            .OrderByDescending(d => d.DocDate).ThenByDescending(d => d.DocNo).Take(take).ToListAsync(ct);
        var dtos = new List<QuickEntryDto>(docs.Count);
        foreach (var d in docs) dtos.Add(await DtoAsync(ctx.Book, d, ct));
        return Results.Ok(dtos);
    }

    private static async Task<IResult> GetAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, HttpResponse response, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var doc = await LoadAsync(ctx.Book, id, ct);
        var dto = await DtoAsync(ctx.Book, doc, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    // ---------- create ----------

    private static async Task<IResult> CreateAsync(
        Guid cid, QuickEntryInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        PermissionService permissions, IEditionProvider editions, Notifier notifier, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var v = new Validator()
            .Check(input.Kind is not null, "kind", "請選擇收入、支出或轉帳。")
            .Check(input.Date is not null, "date", "請輸入日期，例如 115/12/05。")
            .Check(input.PaymentMethod is not null, "paymentMethod", input.Kind == QuickEntryKind.Transfer ? "請選擇轉出的帳戶。" : "請選擇付款方式。")
            .Check(input.Amount is not null, "amount", "請輸入金額。")
            .Optional(input.CounterpartyName, "counterpartyName", "對象", QuickEntryRules.MaxCounterpartyLength)
            .Optional(input.Note, "note", "備註", QuickEntryRules.MaxNoteLength);
        v.ThrowIfInvalid();
        var kind = input.Kind!.Value;
        var date = input.Date!.Value;
        var method = input.PaymentMethod!.Value;
        var amount = input.Amount!.Value;
        var toMethod = kind == QuickEntryKind.Transfer ? input.ToPaymentMethod : null;
        var category = kind == QuickEntryKind.Transfer ? null : input.CategoryCode;
        var counterparty = Validator.Clean(input.CounterpartyName);
        var note = Validator.Clean(input.Note);
        QuickEntryRules.ValidateAmount(amount);
        var plan = QuickEntryRules.Plan(kind, category, method, toMethod);
        var invoiceNo = QuickEntryRules.NormalizeInvoiceNo(input.HasInvoice == true, input.InvoiceNo);

        var edition = await editions.GetCurrentEditionAsync(ct);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        // Decided before the transaction: the system database is read here, not written.
        var mayApprove = await permissions.HasAsync(ctx.UserId, Modules.GeneralLedger, PermissionAction.Approve, cid, ct);
        var mayPost = await permissions.HasAsync(ctx.UserId, Modules.GeneralLedger, PermissionAction.Post, cid, ct);

        var doc = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            // 04-api.md: the trial check first, counted inside this (BEGIN IMMEDIATE) transaction.
            TrialGuard.EnsureCanCreate(edition, await TrialCounter.CountAsync(ctx.Book, ct));
            await EnsurePeriodOpenAsync(ctx, date, ct);
            var bank = await BankLinks.ResolveAsync(ctx.Book, input.BankAccountId, BankLinks.QuickEntryUsesBank(kind, method, toMethod), ct);
            var byName = await PostableByNameAsync(ctx.Book, ct);
            var debit = BankLinks.Override(plan.DebitAccountName, bank) ?? Resolve(byName, plan.DebitAccountName).Id;
            var credit = BankLinks.Override(plan.CreditAccountName, bank) ?? Resolve(byName, plan.CreditAccountName).Id;
            var lines = new List<JournalLineInput> { new(debit, amount, 0m, null, null), new(credit, 0m, amount, null, null) };
            await ValidateLinesAsync(ctx, lines, ct);
            JournalEngine.EnsureBalanced(lines);

            var now = clock.GetUtcNow();
            var docId = Guid.CreateVersion7();
            var entryId = Guid.CreateVersion7();
            var entry = new JournalEntry
            {
                Id = entryId, EntryDate = date, EntryType = plan.EntryType, Status = EntryStatus.Draft,
                Memo = QuickEntryRules.EntryMemo(kind, category, method, toMethod, counterparty, note),
                SourceType = SourceType, SourceId = docId, CountsTowardTrial = false,
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
                Lines = lines.Select((l, i) => new JournalLine
                {
                    Id = Guid.CreateVersion7(), EntryId = entryId, LineNo = (short)(i + 1), AccountId = l.AccountId,
                    Debit = l.Debit, Credit = l.Credit,
                }).ToList(),
            };
            entry.Status = JournalEngine.Transition(entry.Status, EntryAction.Submit);
            entry.SubmittedBy = ctx.UserId;
            entry.SubmittedAt = now;
            // Someone who may approve their own entries (one-person company, within their limit)
            // gets it posted at once; otherwise it waits in 傳票 for approval.
            if (mayApprove && mayPost && AccessPolicy.CheckApproval(amount, ctx.Role.ApproveLimit, ctx.UserId, ctx.UserId,
                    ctx.Company.EnforceSeparationOfDuties) == AccessDenial.None)
            {
                entry.ApprovedBy = ctx.UserId;
                entry.ApprovedAt = now;
                entry.Status = JournalEngine.Transition(entry.Status, EntryAction.Post, true);
                await AssignNumberAsync(ctx, entry, now, ct);
            }

            var prefix = QuickEntryRules.DocNumberPrefix(date);
            var last = await ctx.Book.Documents.Where(d => d.DocNo.StartsWith(prefix)).MaxAsync(d => (string?)d.DocNo, ct);
            var d = new Document
            {
                Id = docId, DocType = DocumentType.QuickEntry, DocNo = QuickEntryRules.NextDocNumber(date, last), DocDate = date,
                QuickKind = kind, CategoryCode = category, PaymentMethod = method, ToPaymentMethod = toMethod,
                CounterpartyName = counterparty, Note = note, InvoiceNo = invoiceNo, Status = entry.Status,
                Subtotal = amount, Tax = 0m, Total = amount, EntryId = entryId, CountsTowardTrial = true, BankAccountId = bank?.Id,
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
            };
            ctx.Book.JournalEntries.Add(entry);
            ctx.Book.Documents.Add(d);
            await ctx.Book.SaveChangesAsync(ct);
            // 由對帳單建立 (B5): the card takes the statement line it came from.
            await BankLinks.ClaimLineAsync(ctx.Book, input.StatementLineId, bank, BankLinks.SignedBankAmount(d) ?? 0m, docId, ct);
            await ctx.Book.SaveChangesAsync(ct);
            var dto = await DtoAsync(ctx.Book, d, ct);
            await audit.AppendAsync("create", "document", docId.ToString(), null, dto, companyId: cid, userId: ctx.UserId, ct: ct);
            await audit.AppendAsync(entry.Status == EntryStatus.Posted ? "post" : "submit", "journal_entry", entryId.ToString(), null,
                new { entry.Status, entry.EntryNo, entry.SourceType, entry.SourceId }, companyId: cid, userId: ctx.UserId, ct: ct);
            return d;
        }, ct);
        await NotifyTrialAsync(ctx, edition, notifier, ct);
        var result = await DtoAsync(ctx.Book, doc, ct);
        Versioning.SetETag(response, result.Version);
        return Results.Created($"/api/v1/companies/{cid}/quick-entries/{doc.Id}", result);
    }

    // ---------- delete / void ----------

    /// <summary>
    /// Not yet posted: the card and its pending entry are removed and the trial slot released,
    /// like deleting a draft. Posted cards are voided instead (CLAUDE.md rule 4).
    /// </summary>
    private static async Task<IResult> DeleteAsync(
        Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, HttpRequest request, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            if (d.Version != expected) throw ApiErrors.VersionConflict();
            if (d.Status != EntryStatus.Pending)
                throw new ApiException(StatusCodes.Status409Conflict, "QUICK_ENTRY_NOT_DELETABLE", "這筆記錄不能刪除",
                    d.Status == EntryStatus.Posted ? "已過帳的記錄不能刪除，請改用「作廢」。" : "已作廢的記錄不能刪除。");
            var entry = await ctx.Book.JournalEntries.Include(e => e.Lines).FirstAsync(e => e.Id == d.EntryId, ct);
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            var before = await DtoAsync(ctx.Book, d, ct);
            var attachments = await ctx.Book.Attachments.Where(a => a.Entity == AttachmentEntity && a.EntityId == id).ToListAsync(ct);
            ctx.Book.Attachments.RemoveRange(attachments);
            ctx.Book.Documents.Remove(d);
            ctx.Book.JournalEntries.Remove(entry);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("delete", "document", id.ToString(), before, null, companyId: cid, userId: ctx.UserId, ct: ct);
            await audit.AppendAsync("delete", "journal_entry", entry.Id.ToString(), new { entry.Status, entry.SourceId }, null, companyId: cid, userId: ctx.UserId, ct: ct);
            return true;
        }, ct);
        await NotifyTrialAsync(ctx, await editions.GetCurrentEditionAsync(ct), notifier, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> VoidAsync(
        Guid cid, Guid id, VoidInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        PermissionService permissions, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var reason = Validator.Clean(input.Reason);
        new Validator().Required(reason, "reason", "作廢原因", 200).ThrowIfInvalid();
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        // Voiding changes the ledger: the same right as voiding the entry in 傳票.
        await permissions.EnsureAsync(ctx.UserId, Modules.GeneralLedger, PermissionAction.Post, cid, ct);
        var doc = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            var entry = await ctx.Book.JournalEntries.FirstAsync(e => e.Id == d.EntryId, ct);
            await EnsurePeriodOpenAsync(ctx, entry.EntryDate, ct);
            var now = clock.GetUtcNow();
            entry.Status = JournalEngine.Transition(entry.Status, EntryAction.Void);
            entry.VoidedBy = ctx.UserId;
            entry.VoidedAt = now;
            entry.VoidReason = reason;
            entry.Version++;
            entry.UpdatedAt = now;
            entry.UpdatedBy = ctx.UserId;
            d.Status = EntryStatus.Void;
            d.Version++;
            d.UpdatedAt = now;
            d.UpdatedBy = ctx.UserId;
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("void", "document", id.ToString(), null, new { d.Status, Reason = reason }, companyId: cid, userId: ctx.UserId, ct: ct);
            await audit.AppendAsync("void", "journal_entry", entry.Id.ToString(), new { Status = EntryStatus.Posted, entry.EntryNo },
                new { entry.Status, entry.EntryNo, entry.VoidReason }, companyId: cid, userId: ctx.UserId, ct: ct);
            return d;
        }, ct);
        var dto = await DtoAsync(ctx.Book, doc, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    // ---------- attachments ----------

    private static async Task<IResult> UploadAsync(
        Guid cid, Guid id, HttpRequest request, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, CancellationToken ct)
    {
        // Read the form here, after the permission filter, rather than binding IFormFile.
        var file = request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files["file"] : null;
        if (file is null || file.Length == 0)
            throw new ApiException(StatusCodes.Status400BadRequest, "FILE_REQUIRED", "沒有收到檔案", "請選擇收據照片或 PDF 檔後再上傳。");
        if (file.Length > MaxAttachmentBytes)
            throw new ApiException(StatusCodes.Status413PayloadTooLarge, "FILE_TOO_LARGE", "檔案太大",
                $"每個附件最大 10 MB，這個檔案有 {file.Length / 1024 / 1024.0:0.#} MB。請縮小照片後再上傳。");
        if (!AllowedMimes.ContainsKey(file.ContentType))
            throw new ApiException(StatusCodes.Status415UnsupportedMediaType, "FILE_TYPE_NOT_ALLOWED", "不支援的檔案格式",
                "收據附件只接受 JPEG、PNG、WebP、HEIC 圖片或 PDF 檔。");
        var name = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(name)) name = "receipt";
        if (name.Length > 200) name = name[^200..];
        byte[] content;
        using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms, ct);
            content = ms.ToArray();
        }

        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var attachment = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var d = await LoadAsync(ctx.Book, id, ct);
            if (d.Status == EntryStatus.Void)
                throw new ApiException(StatusCodes.Status409Conflict, "DOCUMENT_VOID", "這筆記錄已作廢", "已作廢的記錄不能再加附件。");
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            if (await ctx.Book.Attachments.CountAsync(a => a.Entity == AttachmentEntity && a.EntityId == id, ct) >= MaxAttachmentsPerEntry)
                throw new ApiException(StatusCodes.Status409Conflict, "TOO_MANY_ATTACHMENTS", "附件數量已達上限",
                    $"每筆記錄最多 {MaxAttachmentsPerEntry} 個附件。");
            var a = new Attachment
            {
                Id = Guid.CreateVersion7(), Entity = AttachmentEntity, EntityId = id, FileName = name, Mime = file.ContentType.ToLowerInvariant(),
                Size = content.LongLength, Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)), Content = content,
                UploadedBy = ctx.UserId, UploadedAt = clock.GetUtcNow(),
            };
            ctx.Book.Attachments.Add(a);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "attachment", a.Id.ToString(), null, new { a.Entity, a.EntityId, a.FileName, a.Mime, a.Size, a.Sha256 },
                companyId: cid, userId: ctx.UserId, ct: ct);
            return a;
        }, ct);
        return Results.Created($"/api/v1/companies/{cid}/quick-entries/{id}/attachments/{attachment.Id}",
            new AttachmentDto(attachment.Id, attachment.FileName, attachment.Mime, attachment.Size, attachment.UploadedAt));
    }

    private static async Task<IResult> DownloadAsync(Guid cid, Guid id, Guid aid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var a = await ctx.Book.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == aid && x.Entity == AttachmentEntity && x.EntityId == id, ct)
            ?? throw ApiErrors.NotFound("附件");
        return Results.File(a.Content, a.Mime, a.FileName);
    }

    // ---------- helpers ----------

    private static async Task<Document> LoadAsync(CompanyDbContext book, Guid id, CancellationToken ct) =>
        await book.Documents.FirstOrDefaultAsync(d => d.Id == id && d.DocType == DocumentType.QuickEntry, ct) ?? throw ApiErrors.NotFound("簡易記帳");

    /// <summary>Active detail accounts by name (account names are unique among them, decisions A8).</summary>
    private static async Task<Dictionary<string, Account>> PostableByNameAsync(CompanyDbContext book, CancellationToken ct) =>
        (await book.Accounts.AsNoTracking().Where(a => a.IsPostable && a.IsActive).ToListAsync(ct))
        .GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());

    private static Account Resolve(Dictionary<string, Account> byName, string name) =>
        byName.TryGetValue(name, out var a)
            ? a
            : throw new ApiException(StatusCodes.Status422UnprocessableEntity, "QUICK_ENTRY_ACCOUNT_MISSING", "找不到對應的科目",
                $"科目表裡沒有啟用中的明細科目「{name}」。請到「會計科目」新增或啟用名稱為「{name}」的明細科目，或改用傳票輸入。");

    /// <summary>Two decimals on the wire ("25000.00") whatever scale the stored value has.</summary>
    private static decimal WithCents(decimal amount) => amount + 0.00m;

    private static async Task<QuickEntryDto> DtoAsync(CompanyDbContext book, Document d, CancellationToken ct)
    {
        var entry = d.EntryId is null ? null : await book.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == d.EntryId, ct);
        var ids = entry?.Lines.Select(l => l.AccountId).ToList() ?? [];
        var accounts = await book.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var lines = (entry?.Lines ?? []).OrderBy(l => l.LineNo).Select(l =>
        {
            var a = accounts.GetValueOrDefault(l.AccountId);
            return new QuickEntryLineDto(l.Debit != 0 ? Side.Debit : Side.Credit, l.AccountId, a?.Code ?? "", a?.Name ?? "", WithCents(l.Debit != 0 ? l.Debit : l.Credit));
        }).ToList();
        var attachments = await book.Attachments.AsNoTracking().Where(a => a.Entity == AttachmentEntity && a.EntityId == d.Id)
            .OrderBy(a => a.UploadedAt).Select(a => new AttachmentDto(a.Id, a.FileName, a.Mime, a.Size, a.UploadedAt)).ToListAsync(ct);
        return new QuickEntryDto(d.Id, d.DocNo, d.DocDate, d.QuickKind ?? QuickEntryKind.Expense, d.CategoryCode,
            QuickEntryRules.FindCategory(d.CategoryCode)?.Label, d.PaymentMethod ?? PaymentMethod.Cash, d.ToPaymentMethod, WithCents(d.Total),
            d.CounterpartyName, d.Note, d.InvoiceNo, d.Status, d.EntryId, entry?.EntryNo, d.BankAccountId, d.Version, lines, attachments);
    }
}

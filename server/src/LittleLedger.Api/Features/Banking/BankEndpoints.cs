using System.Security.Claims;
using System.Text;
using LittleLedger.Api.Features.Accounts;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Banking;
using LittleLedger.Core.Domain;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Banking;

public sealed record BankAccountInput(string? Name, string? BankCode, string? AccountNo, Guid? AccountId, bool? IsActive);

public sealed record BankAccountDto(
    Guid Id, string Name, string BankCode, string AccountNoMasked, string? AccountNo, Guid AccountId, string AccountCode, string AccountName,
    bool IsActive, int UnmatchedLines, int Version);

public sealed record StatementLineDto(
    Guid Id, DateOnly Date, string Description, decimal Amount, decimal? Balance, Guid? MatchedDocumentId, string? MatchedDocNo,
    string? MatchedDocType, Guid ImportBatchId);

public sealed record ImportResultDto(Guid BatchId, int Imported, int Duplicates, int Matched, IReadOnlyList<string> Problems);

public sealed record MatchResultDto(int Matched);

public sealed record ManualMatchInput(Guid? DocumentId);

/// <summary>
/// 銀行帳戶與對帳單 (B5, 04-api.md /bank-accounts). Imported statement lines are not trial records
/// (01-product-and-trial.md); the 收付款單 created from them are.
/// </summary>
public static class BankEndpoints
{
    public const int MaxCsvBytes = 5 * 1024 * 1024;

    public static IEndpointRouteBuilder MapBankEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/bank-accounts").WithTags("BankAccounts");
        g.MapGet("/", ListAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapGet("/{id:guid}", GetAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        g.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        g.MapPost("/{id:guid}/statements", ImportAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        g.MapGet("/{id:guid}/statement-lines", LinesAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapPost("/{id:guid}/match", AutoMatchAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        g.MapPost("/{id:guid}/statement-lines/{lid:guid}/match", MatchAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        g.MapDelete("/{id:guid}/statement-lines/{lid:guid}/match", UnmatchAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        return app;
    }

    // ---------- bank accounts ----------

    private static async Task<IResult> ListAsync(Guid cid, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct);
        var list = await book.BankAccounts.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct);
        var result = new List<BankAccountDto>();
        foreach (var b in list) result.Add(await DtoAsync(book, b, null, ct));
        return Results.Ok(result);
    }

    /// <summary>The full account number only for roles allowed to see sensitive fields.</summary>
    private static async Task<IResult> GetAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, FieldProtector protector,
        HttpResponse response, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct);
        var b = await book.BankAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiErrors.NotFound("銀行帳戶");
        var userId = principal.RequiredUserId();
        var sensitive = await db.UserCompanyRoles.AsNoTracking().AnyAsync(r => r.UserId == userId && r.CompanyId == cid && r.CanViewSensitive, ct);
        var dto = await DtoAsync(book, b, sensitive ? Reveal(protector, b) : null, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    private static async Task<IResult> CreateAsync(Guid cid, BankAccountInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        FieldProtector protector, AuditWriter audit, TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var (name, code, number, isActive) = Validate(input, requireNumber: true);
        var userId = principal.RequiredUserId();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var account = await BookTransactions.RunAsync(db, book, async () =>
        {
            var ledgerAccount = await LedgerAccountAsync(book, input.AccountId, ct);
            await EnsureNotDuplicateAsync(book, protector, code, number!, null, ct);
            var now = clock.GetUtcNow();
            var b = new BankAccount
            {
                Id = Guid.CreateVersion7(), Name = name, BankCode = code, AccountNoEnc = protector.Protect(number!), AccountNoLast4 = number![^4..],
                AccountId = ledgerAccount, IsActive = isActive, CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId,
            };
            book.BankAccounts.Add(b);
            await book.SaveChangesAsync(ct);
            // The audit log never holds the full number.
            await audit.AppendAsync("create", "bank_account", b.Id.ToString(), null, await DtoAsync(book, b, null, ct), companyId: cid, userId: userId, ct: ct);
            return b;
        }, ct);
        var dto = await DtoAsync(book, account, null, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Created($"/api/v1/companies/{cid}/bank-accounts/{account.Id}", dto);
    }

    private static async Task<IResult> UpdateAsync(Guid cid, Guid id, BankAccountInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        FieldProtector protector, AuditWriter audit, TimeProvider clock, HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        var (name, code, number, isActive) = Validate(input, requireNumber: false);
        var userId = principal.RequiredUserId();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var account = await BookTransactions.RunAsync(db, book, async () =>
        {
            var b = await book.BankAccounts.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiErrors.NotFound("銀行帳戶");
            if (b.Version != expected) throw ApiErrors.VersionConflict();
            var before = await DtoAsync(book, b, null, ct);
            var ledgerAccount = await LedgerAccountAsync(book, input.AccountId ?? b.AccountId, ct);
            if (ledgerAccount != b.AccountId && await book.Documents.AnyAsync(d => d.BankAccountId == id && d.Status != EntryStatus.Void, ct))
                throw new ApiException(StatusCodes.Status409Conflict, "BANK_ACCOUNT_IN_USE", "不能更換會計科目",
                    "已經有單據使用這個銀行帳戶，更換會計科目會讓帳上的銀行存款對不起來；請新增一個銀行帳戶。");
            if (number is not null)
            {
                await EnsureNotDuplicateAsync(book, protector, code, number, id, ct);
                b.AccountNoEnc = protector.Protect(number);
                b.AccountNoLast4 = number[^4..];
            }
            b.Name = name;
            b.BankCode = code;
            b.AccountId = ledgerAccount;
            b.IsActive = isActive;
            b.Version++;
            b.UpdatedAt = clock.GetUtcNow();
            b.UpdatedBy = userId;
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "bank_account", id.ToString(), before, await DtoAsync(book, b, null, ct), companyId: cid, userId: userId, ct: ct);
            return b;
        }, ct);
        var dto = await DtoAsync(book, account, null, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    // ---------- statements ----------

    /// <summary>CSV import (multipart field <c>file</c>); exact repeats of lines already imported are skipped, then auto-matching runs.</summary>
    private static async Task<IResult> ImportAsync(Guid cid, Guid id, HttpRequest request, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        AuditWriter audit, TimeProvider clock, CancellationToken ct)
    {
        var file = request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files["file"] : null;
        if (file is null || file.Length == 0)
            throw new ApiException(StatusCodes.Status400BadRequest, "FILE_REQUIRED", "沒有收到檔案", "請選擇從網路銀行匯出的對帳單 CSV 檔。");
        if (file.Length > MaxCsvBytes)
            throw new ApiException(StatusCodes.Status413PayloadTooLarge, "FILE_TOO_LARGE", "檔案太大", "對帳單 CSV 最大 5 MB，請縮短期間分次匯出。");
        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }
        var parsed = BankStatementCsv.Parse(BankStatementCsv.Decode(bytes));
        if (parsed.Rows.Count == 0)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "STATEMENT_EMPTY", "沒有可匯入的明細",
                parsed.Errors.Count > 0 ? string.Join(" ", parsed.Errors.Take(5)) : "檔案裡沒有任何交易明細。");

        var userId = principal.RequiredUserId();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var result = await BookTransactions.RunAsync(db, book, async () =>
        {
            var bank = await book.BankAccounts.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw ApiErrors.NotFound("銀行帳戶");
            var from = parsed.Rows.Min(r => r.Date);
            var existing = (await book.BankStatementLines.AsNoTracking().Where(l => l.BankAccountId == id && l.TxnDate >= from).ToListAsync(ct))
                .Select(Key).ToList();
            var batch = Guid.CreateVersion7();
            var now = clock.GetUtcNow();
            var imported = 0;
            var duplicates = 0;
            foreach (var row in parsed.Rows)
            {
                var key = (row.Date, row.Amount, row.Description, row.Balance);
                // The same line twice in one export is legitimate (two equal payments), so only
                // lines that were already in the books before this import count as repeats.
                if (existing.Remove(key))
                {
                    duplicates++;
                    continue;
                }
                book.BankStatementLines.Add(new BankStatementLine
                {
                    Id = Guid.CreateVersion7(), BankAccountId = id, TxnDate = row.Date, Description = row.Description, Amount = row.Amount,
                    Balance = row.Balance, ImportBatchId = batch, ImportedAt = now, ImportedBy = userId,
                });
                imported++;
            }
            await book.SaveChangesAsync(ct);
            var matched = await RunMatchAsync(book, bank, ct);
            await audit.AppendAsync("import", "bank_statement", batch.ToString(), null,
                new { BankAccountId = id, Imported = imported, Duplicates = duplicates, Matched = matched, File = file.FileName }, companyId: cid, userId: userId, ct: ct);
            return new ImportResultDto(batch, imported, duplicates, matched, parsed.Errors);
        }, ct);
        return Results.Ok(result);
    }

    private static async Task<IResult> LinesAsync(Guid cid, Guid id, DateOnly? from, DateOnly? to, bool? unmatched, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct);
        if (!await book.BankAccounts.AnyAsync(b => b.Id == id, ct)) throw ApiErrors.NotFound("銀行帳戶");
        var q = book.BankStatementLines.AsNoTracking().Where(l => l.BankAccountId == id);
        if (from is not null) q = q.Where(l => l.TxnDate >= from);
        if (to is not null) q = q.Where(l => l.TxnDate <= to);
        if (unmatched == true) q = q.Where(l => l.MatchedDocumentId == null);
        var lines = await q.OrderByDescending(l => l.TxnDate).ThenByDescending(l => l.Id).Take(1000).ToListAsync(ct);
        var docIds = lines.Where(l => l.MatchedDocumentId != null).Select(l => l.MatchedDocumentId!.Value).ToList();
        var docs = await book.Documents.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        return Results.Ok(lines.Select(l =>
        {
            var d = l.MatchedDocumentId is { } mid ? docs.GetValueOrDefault(mid) : null;
            return new StatementLineDto(l.Id, l.TxnDate, l.Description, Money(l.Amount), l.Balance is { } b ? Money(b) : null, l.MatchedDocumentId,
                d?.DocNo, d is null ? null : SnakeCase.Of(d.DocType), l.ImportBatchId);
        }));
    }

    private static async Task<IResult> AutoMatchAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var matched = await BookTransactions.RunAsync(db, book, async () =>
        {
            var bank = await book.BankAccounts.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw ApiErrors.NotFound("銀行帳戶");
            var n = await RunMatchAsync(book, bank, ct);
            if (n > 0) await audit.AppendAsync("match", "bank_statement", id.ToString(), null, new { Matched = n }, companyId: cid, userId: principal.RequiredUserId(), ct: ct);
            return n;
        }, ct);
        return Results.Ok(new MatchResultDto(matched));
    }

    /// <summary>Manual match: the document must use this bank account with the same signed amount (any date).</summary>
    private static async Task<IResult> MatchAsync(Guid cid, Guid id, Guid lid, ManualMatchInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        AuditWriter audit, CancellationToken ct)
    {
        new Validator().Check(input.DocumentId is not null, "documentId", "請選擇要配對的單據。").ThrowIfInvalid();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        await BookTransactions.RunAsync(db, book, async () =>
        {
            var bank = await book.BankAccounts.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw ApiErrors.NotFound("銀行帳戶");
            var line = await book.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lid && l.BankAccountId == id, ct) ?? throw ApiErrors.NotFound("對帳單明細");
            if (line.MatchedDocumentId is not null)
                throw new ApiException(StatusCodes.Status409Conflict, "STATEMENT_LINE_MATCHED", "對帳單明細已配對", "這筆明細已經配對，請先取消配對。");
            var candidate = (await CandidatesAsync(book, bank, ct)).FirstOrDefault(c => c.Id == input.DocumentId)
                ?? throw new ApiException(StatusCodes.Status422UnprocessableEntity, "DOCUMENT_NOT_MATCHABLE", "這張單據不能配對",
                    "只能配對使用這個銀行帳戶、尚未作廢、還沒配對過的簡易記帳、收款單或扣繳付款。");
            if (candidate.Amount != line.Amount)
                throw new ApiException(StatusCodes.Status422UnprocessableEntity, "STATEMENT_AMOUNT_MISMATCH", "金額不同",
                    $"對帳單是 {RoundingRules.Display(line.Amount)}，單據 {candidate.DocNo} 是 {RoundingRules.Display(candidate.Amount)}，不能配對。");
            line.MatchedDocumentId = candidate.Id;
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("match", "bank_statement_line", lid.ToString(), null, new { DocumentId = candidate.Id, candidate.DocNo },
                companyId: cid, userId: principal.RequiredUserId(), ct: ct);
            return true;
        }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> UnmatchAsync(Guid cid, Guid id, Guid lid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        await BookTransactions.RunAsync(db, book, async () =>
        {
            var line = await book.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lid && l.BankAccountId == id, ct) ?? throw ApiErrors.NotFound("對帳單明細");
            if (line.MatchedDocumentId is null) return false;
            var before = line.MatchedDocumentId;
            line.MatchedDocumentId = null;
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("unmatch", "bank_statement_line", lid.ToString(), new { DocumentId = before }, null, companyId: cid, userId: principal.RequiredUserId(), ct: ct);
            return true;
        }, ct);
        return Results.NoContent();
    }

    // ---------- helpers ----------

    private static async Task<int> RunMatchAsync(CompanyDbContext book, BankAccount bank, CancellationToken ct)
    {
        var lines = await book.BankStatementLines.Where(l => l.BankAccountId == bank.Id && l.MatchedDocumentId == null).ToListAsync(ct);
        if (lines.Count == 0) return 0;
        var matches = BankMatching.Match(lines.Select(l => new MatchLine(l.Id, l.TxnDate, l.Amount)), await CandidatesAsync(book, bank, ct));
        foreach (var l in lines)
        {
            if (matches.TryGetValue(l.Id, out var doc)) l.MatchedDocumentId = doc;
        }
        await book.SaveChangesAsync(ct);
        return matches.Count;
    }

    /// <summary>
    /// Non-void quick entries and receipts that moved money through this bank account (or through
    /// 銀行存款 without naming an account, when this account books to 銀行存款) and are not matched yet.
    /// </summary>
    private static async Task<List<MatchCandidate>> CandidatesAsync(CompanyDbContext book, BankAccount bank, CancellationToken ct)
    {
        var generic = await book.Accounts.AsNoTracking().Where(a => a.Name == BankLinks.GenericBankAccountName && a.IsPostable)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        var includeUnnamed = generic == bank.AccountId;
        var matched = book.BankStatementLines.Where(l => l.MatchedDocumentId != null).Select(l => l.MatchedDocumentId);
        var docs = await book.Documents.AsNoTracking()
            .Where(d => d.Status != EntryStatus.Void && (d.DocType == DocumentType.QuickEntry || d.DocType == DocumentType.Receipt || d.DocType == DocumentType.Payment)
                        && (d.BankAccountId == bank.Id || (includeUnnamed && d.BankAccountId == null))
                        && !matched.Contains(d.Id))
            .ToListAsync(ct);
        return docs.Select(d => (d, amount: BankLinks.SignedBankAmount(d)))
            .Where(x => x.amount is not null)
            .Select(x => new MatchCandidate(x.d.Id, x.d.DocNo, x.d.DocDate, x.amount!.Value))
            .ToList();
    }

    private static (string Name, string Code, string? Number, bool IsActive) Validate(BankAccountInput input, bool requireNumber)
    {
        var name = Validator.Clean(input.Name);
        var code = Validator.Clean(input.BankCode);
        var number = BankMatching.NormalizeAccountNo(input.AccountNo);
        var v = new Validator()
            .Required(name, "name", "帳戶名稱", 60)
            .Check(code is not null && code.All(char.IsAsciiDigit) && code.Length is 3 or 7, "bankCode", "銀行代碼請輸入 3 碼（例如台灣銀行 004），或 7 碼含分行代碼。");
        if (requireNumber || !string.IsNullOrWhiteSpace(input.AccountNo))
            v.Check(number is not null, "accountNo", "帳號請輸入 6 到 20 位數字，可以有連字號，例如 123-45-678901。");
        v.ThrowIfInvalid();
        return (name!, code!, number, input.IsActive ?? true);
    }

    /// <summary>A bank account books to an active detail asset account; default 銀行存款.</summary>
    private static async Task<Guid> LedgerAccountAsync(CompanyDbContext book, Guid? accountId, CancellationToken ct)
    {
        var account = accountId is null
            ? await book.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Name == BankLinks.GenericBankAccountName && a.IsPostable && a.IsActive, ct)
            : await book.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "INVALID_ACCOUNT", "請選擇會計科目",
                accountId is null ? "科目表裡沒有「銀行存款」，請選擇這個銀行帳戶要記到哪個資產科目。" : "找不到這個會計科目，請重新選擇。");
        AccountRules.EnsurePostable(account);
        if (account.Category != AccountCategory.Asset)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "INVALID_ACCOUNT", "請選擇資產科目",
                $"「{account.Code} {account.Name}」不是資產科目；銀行帳戶要記在銀行存款之類的資產科目。");
        return account.Id;
    }

    private static async Task EnsureNotDuplicateAsync(CompanyDbContext book, FieldProtector protector, string code, string number, Guid? self, CancellationToken ct)
    {
        var last4 = number[^4..];
        var same = await book.BankAccounts.AsNoTracking().Where(b => b.AccountNoLast4 == last4 && b.Id != self).ToListAsync(ct);
        if (same.Any(b => b.BankCode[..3] == code[..3] && Reveal(protector, b) == number))
            throw new ApiException(StatusCodes.Status409Conflict, "BANK_ACCOUNT_DUPLICATE", "銀行帳戶重複", "這個銀行帳號已經建立過了。");
    }

    /// <summary>Decrypts the account number; null when this computer cannot (e.g. books restored elsewhere).</summary>
    private static string? Reveal(FieldProtector protector, BankAccount b)
    {
        try
        {
            return Encoding.UTF8.GetString(protector.Unprotect(b.AccountNoEnc));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (DateOnly, decimal, string, decimal?) Key(BankStatementLine l) => (l.TxnDate, l.Amount, l.Description, l.Balance);

    private static decimal Money(decimal amount) => amount + 0.00m;

    private static async Task<BankAccountDto> DtoAsync(CompanyDbContext book, BankAccount b, string? fullNumber, CancellationToken ct)
    {
        var a = await book.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == b.AccountId, ct);
        var unmatched = await book.BankStatementLines.CountAsync(l => l.BankAccountId == b.Id && l.MatchedDocumentId == null, ct);
        return new BankAccountDto(b.Id, b.Name, b.BankCode, BankMatching.Mask(b.AccountNoLast4), fullNumber, b.AccountId, a?.Code ?? "", a?.Name ?? "",
            b.IsActive, unmatched, b.Version);
    }
}

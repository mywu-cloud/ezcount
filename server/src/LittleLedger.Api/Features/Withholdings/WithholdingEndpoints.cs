using System.Security.Claims;
using LittleLedger.Api.Features.Banking;
using LittleLedger.Api.Features.Journal;
using LittleLedger.Api.Features.TaxParams;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Realtime;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Core.TaxParams;
using LittleLedger.Core.Trial;
using LittleLedger.Core.Validation;
using LittleLedger.Core.Withholding;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using static LittleLedger.Api.Features.Journal.JournalEntryEndpoints;

namespace LittleLedger.Api.Features.Withholdings;

public sealed record CalculateInput(IncomeType? IncomeType, decimal? Gross, DateOnly? PayDate, bool? NhiExempt);

public sealed record CalculationDto(
    IncomeType IncomeType, string FormatCode, decimal Gross, decimal Tax, decimal Nhi, decimal Net, string TaxNote, string NhiNote, string ExpenseAccountName);

public sealed record WithholdingInput(
    IncomeType? IncomeType, string? PayeeName, string? PayeeId, string? PayeeAddress, DateOnly? PayDate, string? PeriodFrom, string? PeriodTo,
    decimal? Gross, bool? NhiExempt, string? DetailCode, PaymentMethod? PaymentMethod, Guid? BankAccountId, Guid? ExpenseAccountId,
    string? Note, Guid? StatementLineId = null);

public sealed record WithholdingDto(
    Guid Id, Guid DocumentId, string DocNo, IncomeType IncomeType, string FormatCode, string IncomeLabel, string PayeeName, string PayeeIdMasked,
    string PayeeAddress, DateOnly PayDate, string PeriodFrom, string PeriodTo, decimal Gross, decimal Tax, decimal Nhi, decimal Net, bool NhiExempt,
    string? DetailCode, PaymentMethod PaymentMethod, Guid? BankAccountId, string? Note, EntryStatus Status, Guid? EntryId, string? EntryNo, int Version);

public sealed record SummaryRowDto(string PayeeIdMasked, string PayeeName, IncomeType IncomeType, string FormatCode, int Payments, decimal Gross, decimal Tax, decimal Nhi, decimal Net);

public sealed record SummaryDto(int Year, IReadOnlyList<SummaryRowDto> Rows, decimal Gross, decimal Tax, decimal Nhi);

public sealed record FilingInfoInput(string? DetailCode, string? PayeeAddress);

public sealed record MediaFileInput(
    int? Year, string? TaxOfficeCode, string? UnitTaxRegNo, string? ContactName, string? ContactPhone, string? ContactEmail, SlipIssueMethod? IssueMethod);

public sealed record WithholdingCodesDto(
    IReadOnlyList<CodeName> TaxOffices, IReadOnlyList<CodeName> ProfessionalKinds, IReadOnlyList<CodeName> RoyaltyKinds, IReadOnlyList<CodeName> OtherIncomeKinds);

/// <summary>
/// 扣繳與二代健保補充保費 (B6): a payment to a resident individual that withholds income tax and
/// the NHI supplement, books 借 費用／貸 代扣所得稅、代扣二代健保補充保費、現金或銀行存款, and keeps
/// the 扣繳紀錄 for the year-end 扣免繳憑單. One payment = 1 trial record; its entry does not count.
/// </summary>
public static class WithholdingEndpoints
{
    public const string SourceType = "document";
    public const string TaxAccountName = "代扣所得稅";
    public const string NhiAccountName = "代扣二代健保補充保費";

    public static IEndpointRouteBuilder MapWithholdingEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/withholdings").WithTags("Withholdings");
        g.MapPost("/calculate", CalculateAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapGet("/", ListAsync).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.Cashbook, PermissionAction.Create);
        g.MapDelete("/{id:guid}", DeleteAsync).RequirePermission(Modules.Cashbook, PermissionAction.Delete);
        g.MapPost("/{id:guid}/void", VoidAsync).RequirePermission(Modules.Cashbook, PermissionAction.Post);
        g.MapGet("/summary", SummaryAsync).RequirePermission(Modules.Report, PermissionAction.View);
        g.MapGet("/codes", () => Results.Ok(new WithholdingCodesDto(WithholdingCodes.TaxOffices, WithholdingCodes.ProfessionalKinds,
            WithholdingCodes.RoyaltyKinds, WithholdingCodes.OtherIncomeKinds))).RequirePermission(Modules.Cashbook, PermissionAction.View);
        g.MapPut("/{id:guid}/filing-info", UpdateFilingInfoAsync).RequirePermission(Modules.Cashbook, PermissionAction.Update);
        g.MapPost("/media-file", MediaFileAsync).RequirePermission(Modules.Report, PermissionAction.Export);
        return app;
    }

    // ---------- calculation ----------

    /// <summary>The legal numbers in force on the payment date; 422 TAX_PARAM_MISSING when one is missing.</summary>
    public static async Task<WithholdingParams> ParamsAsync(TaxParamService taxParams, DateOnly date, CancellationToken ct) =>
        new(await taxParams.GetDecimalAsync(TaxParamKeys.WithholdingSalaryRate, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.WithholdingSalaryThreshold, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.WithholdingOtherRate, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.WithholdingSmallTaxExempt, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.NhiSupplementRate, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.NhiSupplementThreshold, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.NhiSupplementCap, date, ct),
            await taxParams.GetDecimalAsync(TaxParamKeys.MinWageMonthly, date, ct));

    private static async Task<IResult> CalculateAsync(Guid cid, CalculateInput input, TaxParamService taxParams, TimeProvider clock, CancellationToken ct)
    {
        new Validator()
            .Check(input.IncomeType is not null, "incomeType", "請選擇所得類別。")
            .Check(input.Gross is not null, "gross", "請輸入給付總額。")
            .ThrowIfInvalid();
        var date = input.PayDate ?? DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var type = input.IncomeType!.Value;
        var r = WithholdingRules.Calculate(type, input.Gross!.Value, await ParamsAsync(taxParams, date, ct), input.NhiExempt == true);
        return Results.Ok(new CalculationDto(type, WithholdingRules.FormatCode(type), Money(input.Gross!.Value), Money(r.Tax), Money(r.Nhi), Money(r.Net),
            r.TaxNote, r.NhiNote, WithholdingRules.ExpenseAccountName(type)));
    }

    // ---------- reads ----------

    private static async Task<IResult> ListAsync(Guid cid, int? year, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, TimeProvider clock, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var y = year ?? clock.GetLocalNow().Year;
        var rows = await LoadAsync(ctx.Book, y, ct);
        return Results.Ok(rows);
    }

    /// <summary>年度彙總 for the 扣免繳憑單: per payee and income type, void payments excluded.</summary>
    private static async Task<IResult> SummaryAsync(Guid cid, int? year, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, TimeProvider clock, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var y = year ?? clock.GetLocalNow().Year - 1;
        var rows = (await LoadAsync(ctx.Book, y, ct)).Where(w => w.Status != EntryStatus.Void).ToList();
        var groups = rows.GroupBy(w => (w.PayeeIdMasked, w.PayeeName, w.IncomeType))
            .Select(g => new SummaryRowDto(g.Key.PayeeIdMasked, g.Key.PayeeName, g.Key.IncomeType, WithholdingRules.FormatCode(g.Key.IncomeType), g.Count(),
                Money(g.Sum(x => x.Gross)), Money(g.Sum(x => x.Tax)), Money(g.Sum(x => x.Nhi)), Money(g.Sum(x => x.Net))))
            .OrderBy(r => r.FormatCode).ThenBy(r => r.PayeeName).ToList();
        return Results.Ok(new SummaryDto(y, groups, Money(rows.Sum(r => r.Gross)), Money(rows.Sum(r => r.Tax)), Money(rows.Sum(r => r.Nhi))));
    }

    // ---------- create ----------

    private static async Task<IResult> CreateAsync(
        Guid cid, WithholdingInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        PermissionService permissions, IEditionProvider editions, Notifier notifier, TaxParamService taxParams, FieldProtector protector,
        TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var name = Validator.Clean(input.PayeeName);
        var payeeId = Validator.Clean(input.PayeeId)?.ToUpperInvariant();
        var address = Validator.Clean(input.PayeeAddress);
        var v = new Validator()
            .Check(input.IncomeType is not null, "incomeType", "請選擇所得類別。")
            .Required(name, "payeeName", "所得人姓名", 50)
            .Check(name is null || name.Length >= 2, "payeeName", "所得人姓名至少 2 個字。")
            .Check(NationalIdValidator.IsValid(payeeId), "payeeId", "身分證統一編號格式或檢查碼不正確，例如 A123456789。")
            .Required(address, "payeeAddress", "所得人地址", 100)
            .Check(input.PayDate is not null, "payDate", "請輸入給付日期，例如 115/12/05。")
            .Check(input.Gross is not null, "gross", "請輸入給付總額。")
            .Check(input.PaymentMethod is PaymentMethod.Cash or PaymentMethod.Bank, "paymentMethod", "請選擇付款方式：現金或銀行存款。")
            .Optional(input.Note, "note", "備註", QuickEntryRules.MaxNoteLength);
        var detailCode = Validator.Clean(input.DetailCode)?.ToUpperInvariant();
        if (input.IncomeType is { } incomeType && WithholdingCodes.CheckDetailCode(incomeType, detailCode) is { } detailProblem)
            v.Check(false, "detailCode", detailProblem);
        var payDate = input.PayDate ?? default;
        var periodFrom = Validator.Clean(input.PeriodFrom) ?? (input.PayDate is null ? null : $"{payDate:yyyy-MM}");
        var periodTo = Validator.Clean(input.PeriodTo) ?? periodFrom;
        v.Check(IsMonth(periodFrom) && IsMonth(periodTo) && string.CompareOrdinal(periodFrom, periodTo) <= 0 && periodFrom![..4] == $"{payDate:yyyy}" && periodTo![..4] == $"{payDate:yyyy}",
            "periodFrom", "所得所屬期間要在給付年度內，且起月不晚於迄月，例如 2026-01 到 2026-12。");
        v.ThrowIfInvalid();

        var type = input.IncomeType!.Value;
        var gross = input.Gross!.Value;
        var result = WithholdingRules.Calculate(type, gross, await ParamsAsync(taxParams, payDate, ct), input.NhiExempt == true);
        var method = input.PaymentMethod!.Value;
        var edition = await editions.GetCurrentEditionAsync(ct);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var mayApprove = await permissions.HasAsync(ctx.UserId, Modules.GeneralLedger, PermissionAction.Approve, cid, ct);
        var mayPost = await permissions.HasAsync(ctx.UserId, Modules.GeneralLedger, PermissionAction.Post, cid, ct);

        var doc = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            TrialGuard.EnsureCanCreate(edition, await TrialCounter.CountAsync(ctx.Book, ct));
            await EnsurePeriodOpenAsync(ctx, payDate, ct);
            var bank = await BankLinks.ResolveAsync(ctx.Book, input.BankAccountId, method == PaymentMethod.Bank, ct);
            var byName = (await ctx.Book.Accounts.AsNoTracking().Where(a => a.IsPostable && a.IsActive).ToListAsync(ct))
                .GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());
            Guid Named(string accountName) => byName.TryGetValue(accountName, out var a) ? a.Id
                : throw new ApiException(StatusCodes.Status422UnprocessableEntity, "WITHHOLDING_ACCOUNT_MISSING", "找不到對應的科目",
                    $"科目表裡沒有啟用中的明細科目「{accountName}」。請到「會計科目」新增或啟用後再記錄。");
            var expense = input.ExpenseAccountId ?? Named(WithholdingRules.ExpenseAccountName(type));
            var moneyName = QuickEntryRules.PaymentAccountName(method, QuickEntryKind.Expense);
            var money = BankLinks.Override(moneyName, bank) ?? Named(moneyName);

            var lines = new List<JournalLineInput> { new(expense, gross, 0m) };
            if (result.Tax > 0) lines.Add(new JournalLineInput(Named(TaxAccountName), 0m, result.Tax));
            if (result.Nhi > 0) lines.Add(new JournalLineInput(Named(NhiAccountName), 0m, result.Nhi));
            lines.Add(new JournalLineInput(money, 0m, result.Net));
            await ValidateLinesAsync(ctx, lines, ct);
            JournalEngine.EnsureBalanced(lines);

            var now = clock.GetUtcNow();
            var docId = Guid.CreateVersion7();
            var entryId = Guid.CreateVersion7();
            var entry = new JournalEntry
            {
                Id = entryId, EntryDate = payDate, EntryType = EntryType.Payment, Status = EntryStatus.Draft,
                Memo = Truncate($"{WithholdingRules.Label(type)}（{name}）" + (Validator.Clean(input.Note) is { } note ? $" {note}" : "")),
                SourceType = SourceType, SourceId = docId, CountsTowardTrial = false,
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
                Lines = lines.Select((l, i) => new JournalLine
                {
                    Id = Guid.CreateVersion7(), EntryId = entryId, LineNo = (short)(i + 1), AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit,
                }).ToList(),
            };
            entry.Status = JournalEngine.Transition(entry.Status, EntryAction.Submit);
            entry.SubmittedBy = ctx.UserId;
            entry.SubmittedAt = now;
            // Same rule as 簡易記帳: post at once when the recorder may approve their own entry.
            if (mayApprove && mayPost && AccessPolicy.CheckApproval(gross, ctx.Role.ApproveLimit, ctx.UserId, ctx.UserId,
                    ctx.Company.EnforceSeparationOfDuties) == AccessDenial.None)
            {
                entry.ApprovedBy = ctx.UserId;
                entry.ApprovedAt = now;
                entry.Status = JournalEngine.Transition(entry.Status, EntryAction.Post, true);
                await AssignNumberAsync(ctx, entry, now, ct);
            }

            var prefix = DocumentNumbers.Prefix('P', payDate);
            var last = await ctx.Book.Documents.Where(d => d.DocNo.StartsWith(prefix)).MaxAsync(d => (string?)d.DocNo, ct);
            var d = new Document
            {
                Id = docId, DocType = DocumentType.Payment, DocNo = DocumentNumbers.Next('P', payDate, last), DocDate = payDate,
                PaymentMethod = method, BankAccountId = bank?.Id, Note = Validator.Clean(input.Note), Status = entry.Status,
                Subtotal = gross, Tax = result.Tax + result.Nhi, Total = result.Net, EntryId = entryId, CountsTowardTrial = true,
                CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
            };
            var w = new Withholding
            {
                Id = Guid.CreateVersion7(), DocumentId = docId, IncomeType = type, PayeeName = name!, PayeeIdEnc = protector.Protect(payeeId!),
                PayeeIdMasked = Mask(payeeId!), PayeeAddress = address!, PayDate = payDate, PeriodFrom = periodFrom!, PeriodTo = periodTo!,
                GrossAmount = gross, WithholdingTax = result.Tax, NhiSupplement = result.Nhi, NhiExempt = input.NhiExempt == true,
                DetailCode = detailCode,
            };
            ctx.Book.JournalEntries.Add(entry);
            ctx.Book.Documents.Add(d);
            ctx.Book.Withholdings.Add(w);
            await ctx.Book.SaveChangesAsync(ct);
            await BankLinks.ClaimLineAsync(ctx.Book, input.StatementLineId, bank, -result.Net, docId, ct);
            await ctx.Book.SaveChangesAsync(ct);
            // The audit log keeps only the masked ID number.
            await audit.AppendAsync("create", "document", docId.ToString(), null, await DtoAsync(ctx.Book, d, w, ct), companyId: cid, userId: ctx.UserId, ct: ct);
            await audit.AppendAsync(entry.Status == EntryStatus.Posted ? "post" : "submit", "journal_entry", entryId.ToString(), null,
                new { entry.Status, entry.EntryNo, entry.SourceType, entry.SourceId }, companyId: cid, userId: ctx.UserId, ct: ct);
            return (d, w);
        }, ct);
        await NotifyTrialAsync(ctx, edition, notifier, ct);
        var dto = await DtoAsync(ctx.Book, doc.d, doc.w, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Created($"/api/v1/companies/{cid}/withholdings/{doc.w.Id}", dto);
    }

    // ---------- 申報資料 ----------

    /// <summary>
    /// 第 11 欄 and the payee's address are filing data only (not in the ledger), so they can be corrected after posting
    /// before the year-end file — but not on void payments or in a closed period (CLAUDE.md rule 4).
    /// </summary>
    private static async Task<IResult> UpdateFilingInfoAsync(Guid cid, Guid id, FilingInfoInput input, ClaimsPrincipal principal, SystemDbContext db,
        CompanyBooks books, AuditWriter audit, TimeProvider clock, HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        var address = Validator.Clean(input.PayeeAddress);
        var detailCode = Validator.Clean(input.DetailCode)?.ToUpperInvariant();
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var (doc, wh) = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var (w, d) = await LoadOneAsync(ctx.Book, id, ct);
            var v = new Validator().Required(address, "payeeAddress", "所得人地址", 100);
            if (WithholdingCodes.CheckDetailCode(w.IncomeType, detailCode) is { } problem) v.Check(false, "detailCode", problem);
            v.ThrowIfInvalid();
            if (d.Version != expected) throw ApiErrors.VersionConflict();
            if (d.Status == EntryStatus.Void)
                throw new ApiException(StatusCodes.Status409Conflict, "WITHHOLDING_VOID", "這筆記錄已作廢", "已作廢的扣繳付款不會申報，不需要修改申報資料。");
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            var before = new { w.DetailCode, w.PayeeAddress };
            var now = clock.GetUtcNow();
            w.DetailCode = detailCode;
            w.PayeeAddress = address!;
            d.Version++;
            d.UpdatedAt = now;
            d.UpdatedBy = ctx.UserId;
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "document", d.Id.ToString(), before, new { w.DetailCode, w.PayeeAddress }, companyId: cid, userId: ctx.UserId, ct: ct);
            return (d, w);
        }, ct);
        var dto = await DtoAsync(ctx.Book, doc, wh, ct);
        Versioning.SetETag(response, dto.Version);
        return Results.Ok(dto);
    }

    /// <summary>
    /// 年度扣繳媒體檔 (.U8, docs/specs/withholding-u8-114.md). Problems the user must fix first (未過帳、缺業別代號、
    /// 公司資料不全…) come back together as 422 WITHHOLDING_MEDIA_INVALID with a <c>problems</c> list.
    /// </summary>
    private static async Task<IResult> MediaFileAsync(Guid cid, MediaFileInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        AuditWriter audit, FieldProtector protector, TimeProvider clock, CancellationToken ct)
    {
        var today = Periods.PeriodEndpoints.Today(clock);
        var year = input.Year ?? today.Year - 1;
        new Validator()
            .Check(year >= 1912 && year <= today.Year, "year", "請輸入要申報的給付年度，例如 2026（民國 115 年）。")
            .Check(input.IssueMethod is not null, "issueMethod", "請選擇憑單填發方式：免填發、電子憑單或紙本憑單。")
            .ThrowIfInvalid();
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        var c = ctx.Company;
        var filer = new MediaFiler(Validator.Clean(input.TaxOfficeCode)?.ToUpperInvariant() ?? "", c.TaxId ?? "", c.Name, c.Address ?? "", c.OwnerName ?? "",
            Validator.Clean(input.UnitTaxRegNo)?.ToUpperInvariant() ?? Validator.Clean(c.TaxRegNo), Validator.Clean(input.ContactName) ?? "",
            Validator.Clean(input.ContactPhone) ?? "", Validator.Clean(input.ContactEmail), input.IssueMethod!.Value);

        var first = new DateOnly(year, 1, 1);
        var last = new DateOnly(year, 12, 31);
        var rows = await (from w in ctx.Book.Withholdings.AsNoTracking()
                          join d in ctx.Book.Documents.AsNoTracking() on w.DocumentId equals d.Id
                          where w.PayDate >= first && w.PayDate <= last && d.Status != EntryStatus.Void
                          select new { w, d.DocNo, d.Status }).ToListAsync(ct);
        var payments = rows.Select(r => new MediaPayment(r.DocNo, r.w.IncomeType, System.Text.Encoding.UTF8.GetString(protector.Unprotect(r.w.PayeeIdEnc)), r.w.PayeeName, r.w.PayeeAddress,
            r.w.PayDate, r.w.PeriodFrom, r.w.PeriodTo, r.w.GrossAmount, r.w.WithholdingTax, r.w.DetailCode, r.Status == EntryStatus.Posted)).ToList();

        var result = WithholdingMediaFile.Build(year, filer, payments, today);
        if (!result.Ok)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "WITHHOLDING_MEDIA_INVALID", "媒體檔還不能產生",
                $"有 {result.Problems.Count} 個問題要先處理，請依清單修正後再產生。",
                new Dictionary<string, object?> { ["problems"] = result.Problems });

        await db.InWriteTransactionAsync(async () =>
        {
            await audit.AppendAsync("export", "withholding_media", year.ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                new { fileName = result.FileName, slips = result.Slips.Count, taxOffice = filer.TaxOfficeCode, issueMethod = filer.IssueMethod, bytes = result.Content.Length },
                companyId: cid, userId: ctx.UserId, ct: ct);
            return 0;
        }, ct);
        return Results.File(result.Content, "application/octet-stream", result.FileName);
    }

    // ---------- delete / void ----------

    /// <summary>Not yet posted: removed with its entry, releasing the trial slot. Posted: void instead.</summary>
    private static async Task<IResult> DeleteAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        IEditionProvider editions, Notifier notifier, HttpRequest request, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var (w, d) = await LoadOneAsync(ctx.Book, id, ct);
            if (d.Version != expected) throw ApiErrors.VersionConflict();
            if (d.Status != EntryStatus.Pending)
                throw new ApiException(StatusCodes.Status409Conflict, "WITHHOLDING_NOT_DELETABLE", "這筆記錄不能刪除",
                    d.Status == EntryStatus.Posted ? "已過帳的扣繳付款不能刪除，請改用「作廢」。" : "已作廢的記錄不能刪除。");
            await EnsurePeriodOpenAsync(ctx, d.DocDate, ct);
            var before = await DtoAsync(ctx.Book, d, w, ct);
            var entry = await ctx.Book.JournalEntries.FirstAsync(e => e.Id == d.EntryId, ct);
            ctx.Book.Documents.Remove(d);
            ctx.Book.JournalEntries.Remove(entry);
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("delete", "document", d.Id.ToString(), before, null, companyId: cid, userId: ctx.UserId, ct: ct);
            return true;
        }, ct);
        await NotifyTrialAsync(ctx, await editions.GetCurrentEditionAsync(ct), notifier, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> VoidAsync(Guid cid, Guid id, VoidInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books,
        AuditWriter audit, PermissionService permissions, TimeProvider clock, CancellationToken ct)
    {
        var reason = Validator.Clean(input.Reason);
        new Validator().Required(reason, "reason", "作廢原因", 200).ThrowIfInvalid();
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        await permissions.EnsureAsync(ctx.UserId, Modules.GeneralLedger, PermissionAction.Post, cid, ct);
        var (doc, wh) = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var (w, d) = await LoadOneAsync(ctx.Book, id, ct);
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
            d.VoidReason = reason;
            d.Version++;
            d.UpdatedAt = now;
            d.UpdatedBy = ctx.UserId;
            await ctx.Book.SaveChangesAsync(ct);
            await audit.AppendAsync("void", "document", d.Id.ToString(), null, new { d.Status, Reason = reason }, companyId: cid, userId: ctx.UserId, ct: ct);
            await audit.AppendAsync("void", "journal_entry", entry.Id.ToString(), new { Status = EntryStatus.Posted, entry.EntryNo },
                new { entry.Status, entry.EntryNo, entry.VoidReason }, companyId: cid, userId: ctx.UserId, ct: ct);
            return (d, w);
        }, ct);
        return Results.Ok(await DtoAsync(ctx.Book, doc, wh, ct));
    }

    // ---------- helpers ----------

    private static async Task<(Withholding, Document)> LoadOneAsync(CompanyDbContext book, Guid id, CancellationToken ct)
    {
        var w = await book.Withholdings.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiErrors.NotFound("扣繳記錄");
        var d = await book.Documents.FirstAsync(x => x.Id == w.DocumentId, ct);
        return (w, d);
    }

    private static async Task<List<WithholdingDto>> LoadAsync(CompanyDbContext book, int year, CancellationToken ct)
    {
        var first = new DateOnly(year, 1, 1);
        var last = new DateOnly(year, 12, 31);
        var rows = await (from w in book.Withholdings.AsNoTracking()
                          join d in book.Documents.AsNoTracking() on w.DocumentId equals d.Id
                          where w.PayDate >= first && w.PayDate <= last
                          select new { w, d }).ToListAsync(ct);
        var result = new List<WithholdingDto>(rows.Count);
        foreach (var r in rows.OrderByDescending(r => r.w.PayDate).ThenByDescending(r => r.d.DocNo)) result.Add(await DtoAsync(book, r.d, r.w, ct));
        return result;
    }

    private static async Task<WithholdingDto> DtoAsync(CompanyDbContext book, Document d, Withholding w, CancellationToken ct)
    {
        var entryNo = d.EntryId is null ? null : await book.JournalEntries.AsNoTracking().Where(e => e.Id == d.EntryId).Select(e => e.EntryNo).FirstOrDefaultAsync(ct);
        return new WithholdingDto(w.Id, d.Id, d.DocNo, w.IncomeType, WithholdingRules.FormatCode(w.IncomeType), WithholdingRules.Label(w.IncomeType),
            w.PayeeName, w.PayeeIdMasked, w.PayeeAddress, w.PayDate, w.PeriodFrom, w.PeriodTo, Money(w.GrossAmount), Money(w.WithholdingTax),
            Money(w.NhiSupplement), Money(w.GrossAmount - w.WithholdingTax - w.NhiSupplement), w.NhiExempt, w.DetailCode,
            d.PaymentMethod ?? PaymentMethod.Cash, d.BankAccountId, d.Note, d.Status, d.EntryId, entryNo, d.Version);
    }

    /// <summary>A123456789 → A12****789.</summary>
    public static string Mask(string id) => id.Length < 7 ? new string('*', id.Length) : $"{id[..3]}{new string('*', id.Length - 6)}{id[^3..]}";

    private static bool IsMonth(string? s)
    {
        if (s is not { Length: 7 } || s[4] != '-') return false;
        if (!int.TryParse(s[..4], out var year) || year < 1912) return false;
        return int.TryParse(s[5..], out var month) && month >= 1 && month <= 12;
    }

    private static string Truncate(string s) => s.Length <= JournalEngine.MaxMemoLength ? s : s[..JournalEngine.MaxMemoLength];

    private static decimal Money(decimal amount) => amount + 0.00m;
}

using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Accounting;
using LittleLedger.Data.CompanyDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Banking;

/// <summary>
/// How documents that move money through a bank (簡易記帳, 收款單) tie to a bank account and to a
/// statement line (B5). A document names at most one bank account; without one, its bank side
/// is the generic 銀行存款 account.
/// </summary>
public static class BankLinks
{
    public static readonly string GenericBankAccountName = QuickEntryRules.PaymentAccountName(PaymentMethod.Bank, QuickEntryKind.Expense);

    /// <summary>The chosen bank account (must be active), or null; 422 when one is given for a document that does not use the bank.</summary>
    public static async Task<BankAccount?> ResolveAsync(CompanyDbContext book, Guid? bankAccountId, bool usesBank, CancellationToken ct)
    {
        if (bankAccountId is null) return null;
        if (!usesBank)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "BANK_ACCOUNT_NOT_USED", "不需要選銀行帳戶",
                "這筆記錄沒有用到銀行存款，請取消選擇銀行帳戶，或把付款方式改成銀行存款。");
        return await book.BankAccounts.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bankAccountId && b.IsActive, ct)
            ?? throw new ApiException(StatusCodes.Status422UnprocessableEntity, "INVALID_BANK_ACCOUNT", "銀行帳戶不正確",
                "找不到這個銀行帳戶，或它已停用，請重新選擇。");
    }

    /// <summary>The ledger account for a money account name: a chosen bank account replaces 銀行存款.</summary>
    public static Guid? Override(string accountName, BankAccount? bank) =>
        bank is not null && accountName == GenericBankAccountName ? bank.AccountId : null;

    /// <summary>
    /// 由對帳單建立: the document takes the statement line, which must belong to the bank account,
    /// be unmatched and carry exactly the document's signed amount.
    /// </summary>
    public static async Task ClaimLineAsync(CompanyDbContext book, Guid? lineId, BankAccount? bank, decimal signedAmount, Guid documentId, CancellationToken ct)
    {
        if (lineId is null) return;
        if (bank is null)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "BANK_ACCOUNT_REQUIRED", "請選擇銀行帳戶",
                "由對帳單建立時要指定是哪個銀行帳戶。");
        var line = await book.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId && l.BankAccountId == bank.Id, ct)
            ?? throw new ApiException(StatusCodes.Status422UnprocessableEntity, "STATEMENT_LINE_NOT_FOUND", "找不到對帳單明細",
                "這筆對帳單明細不存在或不屬於這個銀行帳戶，請重新整理後再試。");
        if (line.MatchedDocumentId is not null)
            throw new ApiException(StatusCodes.Status409Conflict, "STATEMENT_LINE_MATCHED", "對帳單明細已配對",
                "這筆對帳單明細已經配對到其他單據；若配錯了，請先在銀行對帳取消配對。");
        if (line.Amount != signedAmount)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "STATEMENT_AMOUNT_MISMATCH", "金額與對帳單不同",
                $"對帳單這筆是 {RoundingRules.Display(line.Amount)}，單據是 {RoundingRules.Display(signedAmount)}；由對帳單建立時金額與收支方向要一致。");
        line.MatchedDocumentId = documentId;
    }

    /// <summary>Money in (+) or out (−) of the bank for a document, or null when it does not touch the bank.</summary>
    public static decimal? SignedBankAmount(Document d) => d.DocType switch
    {
        DocumentType.Receipt => d.PaymentMethod == PaymentMethod.Bank ? d.Total : null,
        // 付款並扣繳: the net amount (gross less what was withheld) leaves the bank.
        DocumentType.Payment => d.PaymentMethod == PaymentMethod.Bank ? -d.Total : null,
        DocumentType.QuickEntry => d.QuickKind switch
        {
            QuickEntryKind.Income when d.PaymentMethod == PaymentMethod.Bank => d.Total,
            QuickEntryKind.Expense when d.PaymentMethod == PaymentMethod.Bank => -d.Total,
            QuickEntryKind.Transfer when d.ToPaymentMethod == PaymentMethod.Bank => d.Total,
            QuickEntryKind.Transfer when d.PaymentMethod == PaymentMethod.Bank => -d.Total,
            _ => null,
        },
        _ => null,
    };

    /// <summary>Whether a quick entry uses the bank at all.</summary>
    public static bool QuickEntryUsesBank(QuickEntryKind kind, PaymentMethod method, PaymentMethod? to) =>
        method == PaymentMethod.Bank || (kind == QuickEntryKind.Transfer && to == PaymentMethod.Bank);
}

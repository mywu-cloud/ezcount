using LittleLedger.Data.SystemDb;

namespace LittleLedger.Data.CompanyDb;

/// <summary>bank_accounts (03-data-model.md). The account number is field-encrypted; the last 4 digits are kept for the mask.</summary>
public sealed class BankAccount : Tracked
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string BankCode { get; set; } = "";
    public string AccountNoEnc { get; set; } = "";
    public string AccountNoLast4 { get; set; } = "";
    /// <summary>The ledger account money in this bank account is booked to (e.g. 1113 銀行存款).</summary>
    public Guid AccountId { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>bank_statement_lines: imported, never counted toward the trial.</summary>
public sealed class BankStatementLine
{
    public Guid Id { get; set; }
    public Guid BankAccountId { get; set; }
    public DateOnly TxnDate { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Positive = money in (存入), negative = money out (支出).</summary>
    public decimal Amount { get; set; }
    public decimal? Balance { get; set; }
    public Guid? MatchedDocumentId { get; set; }
    public Guid ImportBatchId { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
    public Guid ImportedBy { get; set; }
}

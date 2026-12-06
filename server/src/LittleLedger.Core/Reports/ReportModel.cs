using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Reports;

public enum ReportName
{
    TrialBalance,
    BalanceSheet,
    IncomeStatement,
    GeneralLedger,
    SubsidiaryLedger,
    ArAging,
}

public enum CompareMode
{
    None,
    /// <summary>上期：the same number of days right before (balance sheet: the day before the period starts).</summary>
    PreviousPeriod,
    /// <summary>去年同期：the same dates one year earlier.</summary>
    PreviousYear,
}

public enum ColumnKind
{
    Text,
    Amount,
    Percent,
}

public enum RowStyle
{
    Normal,
    /// <summary>A heading inside the report (資產, 營業收入, an account in a ledger).</summary>
    Section,
    Subtotal,
    Total,
}

public sealed record ReportColumn(string Key, string Header, ColumnKind Kind);

/// <summary>One cell: text, or an amount (decimal, 2 places), or nothing.</summary>
public sealed record ReportCell(string? Text = null, decimal? Amount = null)
{
    public static readonly ReportCell Empty = new();
    public static ReportCell Of(string? text) => new(Text: text);
    public static ReportCell Money(decimal amount) => new(Amount: amount + 0.00m);
}

/// <summary>
/// A row of a report. <see cref="AccountId"/> and <see cref="EntryId"/> are the drill-down targets
/// (點金額展開): an account opens its 明細分類帳 (for <see cref="DrillFrom"/>–<see cref="DrillTo"/>
/// when set, else the report's dates), a partner its lines, an entry opens the 傳票.
/// </summary>
public sealed record ReportRow(
    IReadOnlyList<ReportCell> Cells, RowStyle Style = RowStyle.Normal, int Level = 0, Guid? AccountId = null, Guid? EntryId = null,
    Guid? PartnerId = null, DateOnly? DrillFrom = null, DateOnly? DrillTo = null);

/// <summary>
/// Every report comes out in this one shape, so JSON, PDF and Excel show the same numbers.
/// Amounts are decimals with 2 places; <see cref="Balanced"/> is set for reports that must balance.
/// </summary>
public sealed record ReportDocument(
    ReportName Name, string Title, string CompanyName, string PeriodText, DateOnly From, DateOnly To,
    IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportRow> Rows, bool? Balanced = null, bool Landscape = false)
{
    public const string Unit = "單位：新台幣元";
}

/// <summary>An account as the report builders need it.</summary>
public sealed record ReportAccount(
    Guid Id, string Code, string Name, AccountCategory Category, Guid? ParentId, bool IsPostable, Side NormalSide);

/// <summary>A line of a posted entry.</summary>
public sealed record LedgerLine(
    Guid EntryId, string? EntryNo, DateOnly Date, EntryType EntryType, string EntryMemo, short LineNo,
    Guid AccountId, Guid? PartnerId, Guid? DeptId, string? Memo, decimal Debit, decimal Credit);

public sealed record ReportOptions(
    DateOnly From, DateOnly To, CompareMode Compare = CompareMode.None, bool IncludeZero = false,
    Guid? AccountId = null, Guid? PartnerId = null);

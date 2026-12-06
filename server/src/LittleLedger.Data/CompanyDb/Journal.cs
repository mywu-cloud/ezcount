using LittleLedger.Core.Accounting;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Data.CompanyDb;

/// <summary>會計期間 (one row per month once it is closed or reopened; missing = open).</summary>
public sealed class Period
{
    public Guid Id { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public PeriodStatus Status { get; set; }
    public Guid? ClosedBy { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>Last 反關帳 (kept after closing again, for the record).</summary>
    public Guid? ReopenedBy { get; set; }
    public DateTimeOffset? ReopenedAt { get; set; }
    public string? ReopenReason { get; set; }
    /// <summary>年結結轉傳票 made when this month (a fiscal year end) was closed; voided on reopen.</summary>
    public Guid? ClosingEntryId { get; set; }
}

/// <summary>傳票 (03-data-model.md journal_entries).</summary>
public sealed class JournalEntry : Tracked
{
    public Guid Id { get; set; }
    /// <summary>Assigned when posting (YYYYMM + 4 digits); null before.</summary>
    public string? EntryNo { get; set; }
    public string? TempNo { get; set; }
    public DateOnly EntryDate { get; set; }
    public EntryType EntryType { get; set; }
    public string Memo { get; set; } = "";
    public EntryStatus Status { get; set; }
    public string? SourceType { get; set; }
    public Guid? SourceId { get; set; }
    public Guid? SubmittedBy { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? PostedBy { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
    /// <summary>Manual entries count toward the trial's 20 records; opening and closing entries do not.</summary>
    public bool CountsTowardTrial { get; set; }

    public List<JournalLine> Lines { get; set; } = [];
}

/// <summary>分錄 (03-data-model.md journal_lines). Exactly one of debit / credit is non-zero (checked by JournalEngine).</summary>
public sealed class JournalLine
{
    public Guid Id { get; set; }
    public Guid EntryId { get; set; }
    public short LineNo { get; set; }
    public Guid AccountId { get; set; }
    public Guid? DeptId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? PartnerId { get; set; }
    public string? Memo { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}

/// <summary>常用分錄範本 (B2). Shared by everyone in the company; only fills the entry form.</summary>
public sealed class JournalTemplate : Tracked
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public EntryType EntryType { get; set; }
    public string Memo { get; set; } = "";

    public List<JournalTemplateLine> Lines { get; set; } = [];
}

public sealed class JournalTemplateLine
{
    public Guid Id { get; set; }
    public Guid TemplateId { get; set; }
    public short LineNo { get; set; }
    public Guid AccountId { get; set; }
    public string? Memo { get; set; }
    /// <summary>0 when the template leaves the amount to be typed in.</summary>
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}

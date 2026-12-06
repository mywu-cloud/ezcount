using LittleLedger.Core.Accounting;
using LittleLedger.Data.CompanyDb;

namespace LittleLedger.Api.Features.Journal;

public sealed record JournalLineInputDto(
    Guid? AccountId, decimal? Debit, decimal? Credit, string? Memo = null, Guid? DeptId = null, Guid? ProjectId = null, Guid? PartnerId = null);

public sealed record JournalEntryInput(DateOnly? EntryDate, EntryType? EntryType, string? Memo, IReadOnlyList<JournalLineInputDto>? Lines);

public sealed record VoidInput(string? Reason);

public sealed record JournalLineDto(
    short LineNo, Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Memo,
    Guid? DeptId, Guid? ProjectId, Guid? PartnerId);

public sealed record JournalEntryDto(
    Guid Id,
    string? EntryNo,
    DateOnly EntryDate,
    EntryType EntryType,
    string Memo,
    EntryStatus Status,
    decimal TotalDebit,
    decimal TotalCredit,
    bool IsBalanced,
    bool CountsTowardTrial,
    Guid? CreatedBy,
    DateTimeOffset CreatedAt,
    Guid? SubmittedBy,
    DateTimeOffset? SubmittedAt,
    Guid? ApprovedBy,
    DateTimeOffset? ApprovedAt,
    Guid? PostedBy,
    DateTimeOffset? PostedAt,
    Guid? VoidedBy,
    DateTimeOffset? VoidedAt,
    string? VoidReason,
    int Version,
    IReadOnlyList<JournalLineDto>? Lines)
{
    public static JournalEntryDto From(JournalEntry e, IReadOnlyDictionary<Guid, Account>? accounts)
    {
        var totals = JournalEngine.Totals(e.Lines.Select(ToInput));
        return new JournalEntryDto(
            e.Id, e.EntryNo, e.EntryDate, e.EntryType, e.Memo, e.Status, totals.Debit + 0.00m, totals.Credit + 0.00m, totals.IsBalanced, e.CountsTowardTrial,
            e.CreatedBy, e.CreatedAt, e.SubmittedBy, e.SubmittedAt, e.ApprovedBy, e.ApprovedAt, e.PostedBy, e.PostedAt,
            e.VoidedBy, e.VoidedAt, e.VoidReason, e.Version,
            accounts is null ? null : e.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var a = accounts.GetValueOrDefault(l.AccountId);
                return new JournalLineDto(l.LineNo, l.AccountId, a?.Code ?? "", a?.Name ?? "", l.Debit + 0.00m, l.Credit + 0.00m, l.Memo, l.DeptId, l.ProjectId, l.PartnerId);
            }).ToList());
    }

    public static JournalLineInput ToInput(JournalLine l) =>
        new(l.AccountId, l.Debit, l.Credit, l.Memo, l.DeptId, l.ProjectId, l.PartnerId);
}

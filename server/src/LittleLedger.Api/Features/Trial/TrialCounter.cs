using LittleLedger.Data.CompanyDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Trial;

/// <summary>
/// Live count of transaction records (01-product-and-trial.md: no stored counter that could be
/// tampered with). Call inside the book's write transaction when guarding a create.
/// Every table with counts_toward_trial is summed here (03-data-model.md 試用版計數查詢).
/// </summary>
public static class TrialCounter
{
    public static async Task<int> CountAsync(CompanyDbContext book, CancellationToken ct) =>
        await book.JournalEntries.CountAsync(e => e.CountsTowardTrial, ct)
        + await book.Documents.CountAsync(d => d.CountsTowardTrial, ct);
}

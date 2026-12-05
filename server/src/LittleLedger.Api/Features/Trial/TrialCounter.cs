using LittleLedger.Data.CompanyDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Trial;

/// <summary>
/// Live count of transaction records (01-product-and-trial.md: no stored counter that could be
/// tampered with). Call inside the book's write transaction when guarding a create.
/// Documents and quick entries are added here when they exist (B3/B4).
/// </summary>
public static class TrialCounter
{
    public static Task<int> CountAsync(CompanyDbContext book, CancellationToken ct) =>
        book.JournalEntries.CountAsync(e => e.CountsTowardTrial, ct);
}

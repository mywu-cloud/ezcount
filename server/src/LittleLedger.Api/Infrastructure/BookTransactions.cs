using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Api.Infrastructure;

public static class BookTransactions
{
    /// <summary>
    /// System database first, then the book (fixed order, no deadlocks). Audit entries are
    /// written in the system transaction before the book commits, so a failed audit undoes the change.
    /// </summary>
    public static Task<T> RunAsync<T>(SystemDbContext db, CompanyDbContext book, Func<Task<T>> work, CancellationToken ct) =>
        db.InWriteTransactionAsync(() => book.InWriteTransactionAsync(work, ct), ct);
}

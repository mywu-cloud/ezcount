namespace LittleLedger.Core.Accounting;

public enum PartnerKind
{
    Customer,
    Vendor,
    Both,
}

public enum AgingBucket
{
    Current,
    Days1To30,
    Days31To60,
    Days61To90,
    Over90,
}

/// <summary>An open receivable: a posted debit on a receivable account for one customer.</summary>
public sealed record OpenItem(Guid LineId, decimal Original, decimal Settled)
{
    public decimal Open => Original - Settled;
}

/// <summary>One line of a 收款單: how much of an open receivable this receipt settles.</summary>
public sealed record AllocationInput(Guid LineId, decimal Amount);

/// <summary>
/// 應收與收款 (B4). In the trial edition receivables come from the ledger: posted debits on a
/// receivable account carrying a customer (partner). A 收款單 settles them; posting it credits the
/// receivable accounts and debits cash or bank through <see cref="JournalEngine"/>.
/// </summary>
public static class ReceivableRules
{
    public const int MaxAllocations = 100;
    public const int MaxPaymentTermsDays = 365;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// 應收帳款 and its sub-accounts (e.g. 應收帳款－信用卡); not the contra account 備抵呆帳－應收帳款,
    /// which is credit-normal and does not start with the name.
    /// </summary>
    public static bool IsReceivableAccount(string name, Side normalSide) =>
        normalSide == Side.Debit && name.StartsWith("應收帳款", StringComparison.Ordinal);

    /// <summary>
    /// Allocations must name distinct open items of the customer, each 0 &lt; amount ≤ open,
    /// with at most 2 decimals. Returns the receipt total.
    /// </summary>
    public static decimal ValidateAllocations(IReadOnlyList<AllocationInput> allocations, IReadOnlyDictionary<Guid, OpenItem> openItems)
    {
        if (allocations.Count == 0)
            throw Invalid("請選擇要沖銷的應收帳款", "收款單至少要沖銷 1 筆應收帳款；請先選客戶，再勾選這次收到的款項。");
        if (allocations.Count > MaxAllocations)
            throw Invalid("沖銷筆數過多", $"一張收款單最多沖銷 {MaxAllocations} 筆應收帳款，請分成兩張收款單。");
        var seen = new HashSet<Guid>();
        var total = 0m;
        for (var i = 0; i < allocations.Count; i++)
        {
            var a = allocations[i];
            var n = i + 1;
            if (!seen.Add(a.LineId))
                throw Invalid("重複沖銷", $"第 {n} 列與前面的列沖銷同一筆應收帳款，請合併成一列。");
            if (!openItems.TryGetValue(a.LineId, out var item))
                throw Invalid("找不到應收帳款", $"第 {n} 列的應收帳款不存在、不屬於這位客戶，或已經被其他收款單沖完，請重新選擇。");
            if (a.Amount <= 0)
                throw Invalid("沖銷金額必須大於 0", $"第 {n} 列的沖銷金額必須大於 0；不收這筆請移除該列。");
            if (!RoundingRules.IsMoney(a.Amount))
                throw Invalid("金額小數位數過多", $"第 {n} 列的金額最多到小數點後 2 位。");
            if (a.Amount > item.Open)
                throw Invalid("沖銷金額超過未收金額",
                    $"第 {n} 列沖銷 {RoundingRules.Display(a.Amount)}，但這筆應收帳款只剩 {RoundingRules.Display(item.Open)} 未收。");
            total += a.Amount;
        }
        return total;
    }

    /// <summary>
    /// Days past due as of <paramref name="asOf"/>, where the due date is the item date plus the
    /// customer's payment terms. Not yet due → <see cref="AgingBucket.Current"/>.
    /// </summary>
    public static AgingBucket Bucket(DateOnly itemDate, int paymentTermsDays, DateOnly asOf)
    {
        var overdue = asOf.DayNumber - itemDate.AddDays(paymentTermsDays).DayNumber;
        return overdue switch
        {
            <= 0 => AgingBucket.Current,
            <= 30 => AgingBucket.Days1To30,
            <= 60 => AgingBucket.Days31To60,
            <= 90 => AgingBucket.Days61To90,
            _ => AgingBucket.Over90,
        };
    }

    /// <summary>單據編輯鎖: free, expired, or already mine → may take it.</summary>
    public static bool CanTakeLock(Guid? holder, DateTimeOffset? expiresAt, Guid me, DateTimeOffset now) =>
        holder is null || holder == me || expiresAt is null || expiresAt <= now;

    /// <summary>Editing needs a lock held by me that has not expired.</summary>
    public static bool HoldsLock(Guid? holder, DateTimeOffset? expiresAt, Guid me, DateTimeOffset now) =>
        holder == me && expiresAt > now;

    private static AccountingRuleException Invalid(string title, string message) => new("INVALID_RECEIPT", title, message);
}

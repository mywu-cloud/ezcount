using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Tests;

public class ReceivableRulesTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly IReadOnlyDictionary<Guid, OpenItem> Open = new Dictionary<Guid, OpenItem>
    {
        [A] = new(A, 30000m, 10000m),
        [B] = new(B, 500m, 0m),
    };

    private static string Fails(params AllocationInput[] allocations) =>
        Assert.Throws<AccountingRuleException>(() => ReceivableRules.ValidateAllocations(allocations, Open)).Message;

    [Fact]
    public void Receivable_accounts_are_debit_accounts_named_應收帳款()
    {
        Assert.True(ReceivableRules.IsReceivableAccount("應收帳款", Side.Debit));
        Assert.True(ReceivableRules.IsReceivableAccount("應收帳款－信用卡", Side.Debit));
        Assert.False(ReceivableRules.IsReceivableAccount("備抵呆帳－應收帳款", Side.Credit));
        Assert.False(ReceivableRules.IsReceivableAccount("應收票據", Side.Debit));
    }

    [Fact]
    public void Allocations_settle_up_to_the_open_amount()
    {
        Assert.Equal(20500m, ReceivableRules.ValidateAllocations([new(A, 20000m), new(B, 500m)], Open));
        Assert.Equal(20000m, new OpenItem(A, 30000m, 10000m).Open);
        Assert.Contains("至少要沖銷 1 筆", Fails());
        Assert.Contains("合併成一列", Fails(new AllocationInput(A, 1m), new(A, 1m)));
        Assert.Contains("不存在", Fails(new AllocationInput(Guid.NewGuid(), 1m)));
        Assert.Contains("必須大於 0", Fails(new AllocationInput(A, 0m)));
        Assert.Contains("小數點後 2 位", Fails(new AllocationInput(A, 0.001m)));
        Assert.Contains("只剩 NT$ 20,000 未收", Fails(new AllocationInput(A, 20000.01m)));
        Assert.Contains("最多沖銷 100 筆", Fails(Enumerable.Range(0, 101).Select(_ => new AllocationInput(A, 1m)).ToArray()));
    }

    [Theory]
    [InlineData("2026-12-01", 0, "2026-12-01", AgingBucket.Current)]
    [InlineData("2026-11-01", 30, "2026-12-01", AgingBucket.Current)]
    [InlineData("2026-11-01", 30, "2026-12-02", AgingBucket.Days1To30)]
    [InlineData("2026-10-01", 0, "2026-10-31", AgingBucket.Days1To30)]
    [InlineData("2026-10-01", 0, "2026-11-01", AgingBucket.Days31To60)]
    [InlineData("2026-09-01", 0, "2026-10-31", AgingBucket.Days31To60)]
    [InlineData("2026-09-01", 0, "2026-11-30", AgingBucket.Days61To90)]
    [InlineData("2026-09-01", 0, "2026-12-01", AgingBucket.Over90)]
    public void Aging_counts_days_past_the_payment_terms(string item, int terms, string asOf, AgingBucket expected) =>
        Assert.Equal(expected, ReceivableRules.Bucket(DateOnly.Parse(item), terms, DateOnly.Parse(asOf)));

    [Fact]
    public void Edit_locks_belong_to_one_person_until_they_expire()
    {
        var me = Guid.NewGuid();
        var other = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-12-05T01:00:00Z");
        Assert.True(ReceivableRules.CanTakeLock(null, null, me, now));
        Assert.True(ReceivableRules.CanTakeLock(me, now.AddMinutes(5), me, now));
        Assert.False(ReceivableRules.CanTakeLock(other, now.AddMinutes(5), me, now));
        Assert.True(ReceivableRules.CanTakeLock(other, now, me, now));
        Assert.True(ReceivableRules.HoldsLock(me, now.AddSeconds(1), me, now));
        Assert.False(ReceivableRules.HoldsLock(me, now, me, now));
        Assert.False(ReceivableRules.HoldsLock(other, now.AddMinutes(5), me, now));
        Assert.Equal(TimeSpan.FromMinutes(15), ReceivableRules.LockDuration);
    }

    [Fact]
    public void Document_numbers_have_a_type_letter()
    {
        var d = new DateOnly(2026, 12, 5);
        Assert.Equal("R2026120001", DocumentNumbers.Next('R', d, null));
        Assert.Equal("R2026120002", DocumentNumbers.Next('R', d, "R2026120001"));
        Assert.Throws<ArgumentException>(() => DocumentNumbers.Next('R', d, "Q2026120001"));
    }
}

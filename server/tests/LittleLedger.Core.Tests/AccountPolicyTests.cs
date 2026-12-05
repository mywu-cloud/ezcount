using LittleLedger.Core.Security;

namespace LittleLedger.Core.Tests;

public class AccountPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Fifth_failure_locks_for_fifteen_minutes()
    {
        short count = 0;
        DateTimeOffset? lockedUntil = null;
        for (var i = 1; i <= 4; i++)
        {
            (count, lockedUntil) = AccountPolicy.RegisterFailure(count, Now);
            Assert.Equal(i, count);
            Assert.Null(lockedUntil);
        }
        (count, lockedUntil) = AccountPolicy.RegisterFailure(count, Now);
        Assert.Equal(0, count);
        Assert.Equal(Now.AddMinutes(15), lockedUntil);
        Assert.True(AccountPolicy.IsLocked(lockedUntil, Now.AddMinutes(14)));
        Assert.False(AccountPolicy.IsLocked(lockedUntil, Now.AddMinutes(15)));
        Assert.False(AccountPolicy.IsLocked(null, Now));
    }

    [Fact]
    public void Password_rules()
    {
        Assert.Empty(AccountPolicy.CheckPassword("amy", "correct-horse"));
        Assert.Contains("密碼至少 8 個字元。", AccountPolicy.CheckPassword("amy", "short"));
        Assert.Contains("密碼不可與登入帳號相同。", AccountPolicy.CheckPassword("amy.chen", "AMY.CHEN"));
        Assert.Contains("新密碼不可與目前密碼相同。", AccountPolicy.CheckPassword("amy", "same-pass-1", "same-pass-1"));
        Assert.Contains("密碼最多 128 個字元。", AccountPolicy.CheckPassword("amy", new string('x', 129)));
        Assert.Contains("密碼至少 8 個字元。", AccountPolicy.CheckPassword("amy", null));
    }
}

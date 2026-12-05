using LittleLedger.Core.Domain;
using LittleLedger.Core.Trial;

namespace LittleLedger.Core.Tests;

public class TrialGuardTests
{
    [Fact]
    public void Trial_allows_the_first_company_only()
    {
        TrialGuard.EnsureCanCreateCompany(Edition.Trial, 0);
        var ex = Assert.Throws<TrialLimitExceededException>(() => TrialGuard.EnsureCanCreateCompany(Edition.Trial, 1));
        Assert.Equal("TRIAL_COMPANY_LIMIT", ex.Code);
        Assert.Equal(1, ex.Used);
        Assert.Equal(1, ex.Limit);
    }

    [Fact]
    public void Trial_allows_three_users()
    {
        TrialGuard.EnsureCanCreateUser(Edition.Trial, 2);
        var ex = Assert.Throws<TrialLimitExceededException>(() => TrialGuard.EnsureCanCreateUser(Edition.Trial, 3));
        Assert.Equal("TRIAL_USER_LIMIT", ex.Code);
        Assert.Equal(3, ex.Limit);
        Assert.Contains("3 位", ex.Message);
    }

    [Theory]
    [InlineData(Edition.Personal)]
    [InlineData(Edition.Business)]
    [InlineData(Edition.Pro)]
    public void Licensed_editions_are_not_limited_by_the_trial_guard(Edition edition)
    {
        TrialGuard.EnsureCanCreateCompany(edition, 5);
        TrialGuard.EnsureCanCreateUser(edition, 50);
    }
}

public class TrialRecordLimitTests
{
    [Fact]
    public void Twentieth_record_is_allowed_and_the_twenty_first_is_not()
    {
        TrialGuard.EnsureCanCreate(Edition.Trial, 19);
        var e = Assert.Throws<TrialLimitExceededException>(() => TrialGuard.EnsureCanCreate(Edition.Trial, 20));
        Assert.Equal("TRIAL_LIMIT_REACHED", e.Code);
        Assert.Equal("試用版已達 20 筆上限", e.Title);
        Assert.Equal("試用版最多可建立 20 筆交易紀錄。輸入正式授權序號後即可繼續使用，現有資料會完整保留。", e.Message);
        Assert.Equal((20, 20), (e.Used, e.Limit));
        TrialGuard.EnsureCanCreate(Edition.Business, 1000);
    }

    [Theory]
    [InlineData(0, 20, false, false)]
    [InlineData(15, 5, false, false)]
    [InlineData(16, 4, true, false)]
    [InlineData(19, 1, true, false)]
    [InlineData(20, 0, false, true)]
    [InlineData(23, 0, false, true)]
    public void Status_for_the_status_bar(int used, int remaining, bool warning, bool full)
    {
        var s = TrialGuard.Status(Edition.Trial, used);
        Assert.Equal(20, s.Limit);
        Assert.Equal(remaining, s.Remaining);
        Assert.Equal(warning, s.IsWarning);
        Assert.Equal(full, s.IsFull);
    }

    [Fact]
    public void Licensed_editions_have_no_limit()
    {
        var s = TrialGuard.Status(Edition.Pro, 57);
        Assert.Null(s.Limit);
        Assert.Null(s.Remaining);
        Assert.False(s.IsWarning || s.IsFull);
    }
}

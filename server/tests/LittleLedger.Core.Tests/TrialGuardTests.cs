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

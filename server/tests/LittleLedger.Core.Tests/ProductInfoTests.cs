using LittleLedger.Core;

namespace LittleLedger.Core.Tests;

public class ProductInfoTests
{
    [Fact]
    public void Name_is_the_working_brand()
    {
        Assert.Equal("小帳房", ProductInfo.Name);
    }

    [Fact]
    public void Version_is_semver()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", ProductInfo.Version);
    }
}

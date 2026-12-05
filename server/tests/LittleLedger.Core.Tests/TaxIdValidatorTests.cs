using LittleLedger.Core.Validation;

namespace LittleLedger.Core.Tests;

public class TaxIdValidatorTests
{
    [Theory]
    [InlineData("22099131")] // weighted digit sum 30
    [InlineData("04595257")] // 40
    [InlineData("10458574")] // 7th digit 7: valid when 28 → 10 counts as 1
    [InlineData("10458575")] // 7th digit 7: valid when 28 → 10 counts as 0
    public void Accepts_valid_numbers(string taxId) => Assert.True(TaxIdValidator.IsValid(taxId));

    [Theory]
    [InlineData("12345678")]
    [InlineData("22099132")]
    [InlineData("10458576")]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("2209913A")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_invalid_numbers(string? taxId) => Assert.False(TaxIdValidator.IsValid(taxId));

    [Fact]
    public void Uses_the_2023_divisible_by_5_rule()
    {
        // Weighted digit sum 5: valid under the current rule, invalid under the old divisible-by-10 rule.
        Assert.True(TaxIdValidator.IsValid("10000004"));
    }
}

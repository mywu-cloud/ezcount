using LittleLedger.Core.Domain;

namespace LittleLedger.Core.Tests;

public class SnakeCaseTests
{
    [Theory]
    [InlineData("General401", "general_401")]
    [InlineData("Mixed403", "mixed_403")]
    [InlineData("UserCompanyRole", "user_company_role")]
    [InlineData("TaxId", "tax_id")]
    [InlineData("Id", "id")]
    [InlineData("PK_AuditLog", "pk_audit_log")]
    public void Converts_names(string input, string expected) => Assert.Equal(expected, SnakeCase.From(input));

    [Fact]
    public void Round_trips_every_enum_value()
    {
        foreach (var v in Enum.GetValues<VatType>()) Assert.Equal(v, SnakeCase.Parse<VatType>(SnakeCase.Of(v)));
        foreach (var v in Enum.GetValues<OrgType>()) Assert.Equal(v, SnakeCase.Parse<OrgType>(SnakeCase.Of(v)));
        foreach (var v in Enum.GetValues<PermissionAction>()) Assert.Equal(v, SnakeCase.Parse<PermissionAction>(SnakeCase.Of(v)));
    }

    [Fact]
    public void Rejects_unknown_values()
    {
        Assert.Throws<FormatException>(() => SnakeCase.Parse<VatType>("general401"));
        Assert.False(SnakeCase.TryParse<VatType>(null, out _));
    }
}

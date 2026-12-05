using System.Text.Json;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Serialization;

namespace LittleLedger.Core.Tests;

public class LedgerJsonTests
{
    private sealed record Sample(decimal Amount, decimal? Limit, VatType Vat, Side Side, string Name);

    private static readonly JsonSerializerOptions Api = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        LedgerJson.Configure(o);
        return o;
    }

    [Fact]
    public void Money_and_enums_round_trip_as_strings()
    {
        var json = JsonSerializer.Serialize(new Sample(12345.50m, null, VatType.General401, Side.Credit, "小帳房"), Api);
        Assert.Contains("\"amount\":\"12345.50\"", json);
        Assert.Contains("\"vat\":\"general_401\"", json);
        Assert.Contains("\"side\":\"credit\"", json);
        Assert.Equal(new Sample(12345.50m, null, VatType.General401, Side.Credit, "小帳房"), JsonSerializer.Deserialize<Sample>(json, Api));
    }

    [Fact]
    public void Storage_keeps_chinese_readable()
    {
        var json = JsonSerializer.Serialize(new { name = "外幣存款" }, LedgerJson.Storage);
        Assert.Equal("{\"name\":\"外幣存款\"}", json);
    }

    [Theory]
    [InlineData("{\"amount\":12.5,\"vat\":\"small\",\"side\":\"debit\",\"name\":\"x\"}", "字串")]
    [InlineData("{\"amount\":\"12,5\",\"vat\":\"small\",\"side\":\"debit\",\"name\":\"x\"}", "不是有效的金額")]
    [InlineData("{\"amount\":\"1\",\"vat\":\"general401\",\"side\":\"debit\",\"name\":\"x\"}", "general_401")]
    [InlineData("{\"amount\":\"1\",\"vat\":3,\"side\":\"debit\",\"name\":\"x\"}", "不是有效的選項")]
    public void Rejects_numbers_bad_amounts_and_unknown_enum_values(string json, string message)
    {
        var ex = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Sample>(json, Api));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Only_ledger_enums_are_converted()
    {
        var json = JsonSerializer.Serialize(new { day = DayOfWeek.Monday }, Api);
        Assert.Equal("{\"day\":1}", json);
    }
}

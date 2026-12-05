using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LittleLedger.Core.Domain;

namespace LittleLedger.Core.Serialization;

/// <summary>JSON settings shared by the API and the audit log.</summary>
public static class LedgerJson
{
    public static void Configure(JsonSerializerOptions o)
    {
        o.Converters.Add(new DecimalStringConverter());
        o.Converters.Add(new SnakeEnumConverterFactory());
    }

    /// <summary>For stored JSON (audit before/after): Chinese kept readable, not \u-escaped.</summary>
    public static readonly JsonSerializerOptions Storage = CreateStorage();

    private static JsonSerializerOptions CreateStorage()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Configure(o);
        return o;
    }
}

/// <summary>
/// Money and quantities travel as strings ("12345.00") so JavaScript never parses them
/// into floating point (CLAUDE.md rule 1). JSON numbers are rejected.
/// </summary>
public sealed class DecimalStringConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("金額必須以字串傳送，例如 \"1234.50\"。");
        var s = reader.GetString();
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw new JsonException($"「{s}」不是有效的金額。");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>Enums as snake_case strings matching the database, e.g. "general_401".</summary>
public sealed class SnakeEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsEnum && (typeToConvert.Namespace?.StartsWith("LittleLedger.Core", StringComparison.Ordinal) ?? false);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(typeToConvert))!;

    private sealed class Converter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var s = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            if (SnakeCase.TryParse<TEnum>(s, out var value)) return value;
            var allowed = string.Join("、", Enum.GetValues<TEnum>().Select(SnakeCase.Of));
            throw new JsonException($"「{s}」不是有效的選項，可用值：{allowed}。");
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
            writer.WriteStringValue(SnakeCase.Of(value));
    }
}

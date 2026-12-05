using System.Text;

namespace LittleLedger.Core.Domain;

/// <summary>Converts identifiers and enum members to the snake_case used in the database and API.</summary>
public static class SnakeCase
{
    /// <summary>"General401" -> "general_401", "UserCompanyRole" -> "user_company_role".</summary>
    public static string From(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0)
            {
                var prev = name[i - 1];
                var boundary =
                    (char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev))) ||
                    (char.IsDigit(c) && char.IsLetter(prev)) ||
                    (char.IsUpper(c) && char.IsUpper(prev) && i + 1 < name.Length && char.IsLower(name[i + 1]));
                if (boundary) sb.Append('_');
            }
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static string Of<TEnum>(TEnum value) where TEnum : struct, Enum => From(value.ToString());

    public static TEnum Parse<TEnum>(string value) where TEnum : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<TEnum>())
        {
            if (Of(candidate) == value) return candidate;
        }
        throw new FormatException($"'{value}' is not a valid {typeof(TEnum).Name}.");
    }

    public static bool TryParse<TEnum>(string? value, out TEnum result) where TEnum : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<TEnum>())
        {
            if (Of(candidate) == value)
            {
                result = candidate;
                return true;
            }
        }
        result = default;
        return false;
    }
}

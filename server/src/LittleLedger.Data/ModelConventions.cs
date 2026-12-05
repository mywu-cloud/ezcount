using System.Globalization;
using LittleLedger.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LittleLedger.Data;

/// <summary>Conventions shared by the system database and company books (03-data-model.md 基準).</summary>
public static class ModelConventions
{
    /// <summary>snake_case table, column, key, foreign-key and index names.</summary>
    public static void ApplySnakeCaseNames(ModelBuilder b)
    {
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
                property.SetColumnName(SnakeCase.From(property.Name));
            foreach (var key in entity.GetKeys())
                key.SetName(SnakeCase.From(key.GetName() ?? ""));
            foreach (var fk in entity.GetForeignKeys())
                fk.SetConstraintName(SnakeCase.From(fk.GetConstraintName() ?? ""));
            foreach (var index in entity.GetIndexes())
                index.SetDatabaseName(SnakeCase.From(index.GetDatabaseName() ?? ""));
        }
    }

    /// <summary>ISO 8601 UTC text, sortable as text.</summary>
    public sealed class UtcIsoConverter() : ValueConverter<DateTimeOffset, string>(
        v => v.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
        v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));

    /// <summary>Enums stored as snake_case text, e.g. "general_401".</summary>
    public sealed class SnakeEnumConverter<TEnum>() : ValueConverter<TEnum, string>(
        v => SnakeCase.Of(v),
        v => SnakeCase.Parse<TEnum>(v))
        where TEnum : struct, Enum;
}

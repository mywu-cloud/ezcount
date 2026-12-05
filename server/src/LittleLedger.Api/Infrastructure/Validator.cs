namespace LittleLedger.Api.Infrastructure;

/// <summary>Collects field errors (camelCase field names, Chinese messages) and throws 400 VALIDATION_FAILED.</summary>
public sealed class Validator
{
    private readonly Dictionary<string, List<string>> _errors = new();

    public Validator Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var list)) _errors[field] = list = [];
        list.Add(message);
        return this;
    }

    public Validator Check(bool ok, string field, string message) => ok ? this : Add(field, message);

    public Validator Required(string? value, string field, string label, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return Add(field, $"請輸入{label}。");
        return Check(value.Trim().Length <= maxLength, field, $"{label}最多 {maxLength} 個字。");
    }

    public Validator Optional(string? value, string field, string label, int maxLength) =>
        Check(value is null || value.Trim().Length <= maxLength, field, $"{label}最多 {maxLength} 個字。");

    public bool HasErrors => _errors.Count > 0;

    public void ThrowIfInvalid()
    {
        if (HasErrors) throw new ValidationFailedException(_errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
    }

    /// <summary>Trims and turns empty strings into null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

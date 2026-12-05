using LittleLedger.Core.Domain;

namespace LittleLedger.Core.Trial;

/// <summary>Trial edition limits (01-product-and-trial.md).</summary>
public static class TrialLimits
{
    public const int MaxCompanies = 1;
    public const int MaxUsers = 3;
    public const int MaxTransactions = 20;
}

public sealed class TrialLimitExceededException(string code, string title, string detail, int used, int limit)
    : Exception(detail)
{
    public string Code { get; } = code;
    public string Title { get; } = title;
    public int Used { get; } = used;
    public int Limit { get; } = limit;
}

/// <summary>Trial usage for the status bar and dashboard; limit/remaining are null for licensed editions.</summary>
public sealed record TrialStatus(Edition Edition, int Used, int? Limit, int? Remaining)
{
    public bool IsWarning => Remaining is { } r && r <= TrialGuard.WarnWhenRemaining && r > 0;
    public bool IsFull => Remaining == 0;
}

/// <summary>
/// Server-side trial checks. Callers pass counts read inside the same database
/// transaction that performs the insert, so concurrent requests cannot both pass.
/// </summary>
public static class TrialGuard
{
    public const string CompanyLimitCode = "TRIAL_COMPANY_LIMIT";
    public const string UserLimitCode = "TRIAL_USER_LIMIT";
    public const string RecordLimitCode = "TRIAL_LIMIT_REACHED";

    /// <summary>Remaining count at or below which the UI warns (01-product-and-trial.md: 16–19 used).</summary>
    public const int WarnWhenRemaining = 4;

    /// <summary>
    /// Called inside the transaction that creates a transaction record (journal entry, quick
    /// entry, document), with <paramref name="used"/> counted in that same transaction.
    /// </summary>
    public static void EnsureCanCreate(Edition edition, int used)
    {
        if (edition == Edition.Trial && used >= TrialLimits.MaxTransactions)
        {
            throw new TrialLimitExceededException(
                RecordLimitCode,
                "試用版已達 20 筆上限",
                "試用版最多可建立 20 筆交易紀錄。輸入正式授權序號後即可繼續使用，現有資料會完整保留。",
                used,
                TrialLimits.MaxTransactions);
        }
    }

    public static TrialStatus Status(Edition edition, int used) =>
        edition == Edition.Trial
            ? new TrialStatus(edition, used, TrialLimits.MaxTransactions, Math.Max(0, TrialLimits.MaxTransactions - used))
            : new TrialStatus(edition, used, null, null);

    public static void EnsureCanCreateCompany(Edition edition, int existingCompanies)
    {
        if (edition == Edition.Trial && existingCompanies >= TrialLimits.MaxCompanies)
        {
            throw new TrialLimitExceededException(
                CompanyLimitCode,
                "試用版只能建立 1 家公司",
                "試用版只能建立 1 個公司帳套。輸入正式授權序號後即可建立更多公司，現有資料會完整保留。",
                existingCompanies,
                TrialLimits.MaxCompanies);
        }
    }

    public static void EnsureCanCreateUser(Edition edition, int existingUsers)
    {
        if (edition == Edition.Trial && existingUsers >= TrialLimits.MaxUsers)
        {
            throw new TrialLimitExceededException(
                UserLimitCode,
                "試用版最多 3 位使用者",
                "試用版最多可建立 3 位使用者（含已停用的帳號）。輸入正式授權序號後即可新增更多使用者。",
                existingUsers,
                TrialLimits.MaxUsers);
        }
    }
}

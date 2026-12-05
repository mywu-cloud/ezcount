namespace LittleLedger.Core.Security;

/// <summary>Password rules and login lockout (05-ui-spec.md 控管: 錯誤 5 次鎖定; A4: 鎖定 15 分鐘).</summary>
public static class AccountPolicy
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromHours(8);

    /// <summary>Returns Chinese messages for every rule the password breaks (empty when valid).</summary>
    public static IReadOnlyList<string> CheckPassword(string username, string? password, string? currentPassword = null)
    {
        var errors = new List<string>();
        password ??= "";
        if (password.Length < MinPasswordLength) errors.Add($"密碼至少 {MinPasswordLength} 個字元。");
        if (password.Length > MaxPasswordLength) errors.Add($"密碼最多 {MaxPasswordLength} 個字元。");
        if (password.Length > 0 && string.Equals(password, username, StringComparison.OrdinalIgnoreCase))
            errors.Add("密碼不可與登入帳號相同。");
        if (currentPassword is not null && password == currentPassword)
            errors.Add("新密碼不可與目前密碼相同。");
        return errors;
    }

    public static bool IsLocked(DateTimeOffset? lockedUntil, DateTimeOffset now) => lockedUntil is { } until && until > now;

    /// <summary>
    /// Records one failed attempt. The 5th consecutive failure locks the account for
    /// 15 minutes and resets the counter, so the next window starts fresh.
    /// </summary>
    public static (short FailedLogins, DateTimeOffset? LockedUntil) RegisterFailure(short failedLogins, DateTimeOffset now)
    {
        var count = (short)(failedLogins + 1);
        return count >= MaxFailedLogins ? ((short)0, now + LockDuration) : (count, null);
    }
}

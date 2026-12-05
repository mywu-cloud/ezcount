using LittleLedger.Api.Security;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Api.Features.Auth;

public sealed record LoginInput(string? Username, string? Password);
public sealed record TotpLoginInput(string? ChallengeToken, string? Code);
public sealed record RefreshInput(string? RefreshToken);
public sealed record ChangePasswordInput(string? CurrentPassword, string? NewPassword);
public sealed record TotpCodeInput(string? Code);
public sealed record TotpDisableInput(string? Password);

public sealed record UserSummary(Guid Id, string Username, string DisplayName)
{
    public static UserSummary From(User u) => new(u.Id, u.Username, u.DisplayName);
}

/// <summary>status = "ok".</summary>
public sealed record SignedIn(
    string Status,
    string AccessToken,
    DateTimeOffset AccessExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAt,
    bool MustChangePassword,
    UserSummary User)
{
    public static SignedIn From(IssuedTokens t, User u) =>
        new("ok", t.AccessToken, t.AccessExpiresAt, t.RefreshToken, t.RefreshExpiresAt, u.MustChangePassword, UserSummary.From(u));
}

/// <summary>status = "totp_required": call POST /auth/totp with the challenge token and a code.</summary>
public sealed record TotpRequired(string Status, string ChallengeToken, DateTimeOffset ChallengeExpiresAt);

public sealed record TotpSetup(string Secret, string OtpauthUri);

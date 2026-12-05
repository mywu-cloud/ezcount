using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Security;
using LittleLedger.Data.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Claims;

namespace LittleLedger.Api.Features.Auth;

public static class AuthEndpoints
{
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TotpSetupLifetime = TimeSpan.FromMinutes(10);

    private sealed record Challenge(Guid UserId, DateTimeOffset ExpiresAt);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/auth").WithTags("Auth");
        group.MapPost("/login", LoginAsync).AllowAnonymous();
        group.MapPost("/totp", TotpLoginAsync).AllowAnonymous();
        group.MapPost("/refresh", RefreshAsync).AllowAnonymous();
        // The caller's own session and account: signing in is enough.
        group.MapPost("/logout", LogoutAsync).RequireSignedIn().WithMetadata(new AllowDuringPasswordChangeAttribute());
        group.MapPost("/change-password", ChangePasswordAsync).RequireSignedIn().WithMetadata(new AllowDuringPasswordChangeAttribute());
        group.MapPost("/totp/setup", TotpSetupAsync).RequireSignedIn();
        group.MapPost("/totp/enable", TotpEnableAsync).RequireSignedIn();
        group.MapPost("/totp/disable", TotpDisableAsync).RequireSignedIn();
        return app;
    }

    private static async Task<IResult> LoginAsync(
        LoginInput input, SystemDbContext db, IPasswordHasher hasher, SessionService sessions, AuditWriter audit,
        IMemoryCache cache, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var username = input.Username?.Trim() ?? "";
        var password = input.Password ?? "";
        new Validator()
            .Check(username.Length > 0, "username", "請輸入帳號。")
            .Check(password.Length > 0, "password", "請輸入密碼。")
            .ThrowIfInvalid();

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == username, ct);
        var now = clock.GetUtcNow();
        var device = http.DeviceName();

        if (user is null)
        {
            hasher.Verify(password, DummyHash.Value); // same work as a real check: no username probing by timing
            await db.InWriteTransactionAsync(async () =>
            {
                await audit.AppendAsync("login_failed", "user", null, null, new { username, reason = "unknown_user", device }, ct: ct);
                return 0;
            }, ct);
            throw ApiErrors.InvalidCredentials();
        }

        if (AccountPolicy.IsLocked(user.LockedUntil, now)) throw ApiErrors.AccountLocked(user.LockedUntil!.Value, now);

        if (!hasher.Verify(password, user.PasswordHash))
        {
            await RegisterFailureAsync(db, audit, user.Id, "wrong_password", device, now, ct);
            throw ApiErrors.InvalidCredentials();
        }

        if (!AccountState.CanSignIn(user, clock))
        {
            await db.InWriteTransactionAsync(async () =>
            {
                await audit.AppendAsync("login_failed", "user", user.Id.ToString(), null,
                    new { reason = user.Status == Core.Domain.UserStatus.Disabled ? "disabled" : "expired", device }, userId: user.Id, ct: ct);
                return 0;
            }, ct);
            throw user.Status == Core.Domain.UserStatus.Disabled ? ApiErrors.AccountDisabled() : ApiErrors.AccountExpired();
        }

        if (user.TotpSecretEnc is not null)
        {
            var token = AuthTokens.New(AuthTokens.ChallengePrefix);
            var expires = now + ChallengeLifetime;
            cache.Set(ChallengeKey(token), new Challenge(user.Id, expires), ChallengeLifetime);
            return Results.Ok(new TotpRequired("totp_required", token, expires));
        }

        return Results.Ok(await CompleteSignInAsync(db, sessions, audit, user.Id, device, "password", ct));
    }

    private static async Task<IResult> TotpLoginAsync(
        TotpLoginInput input, SystemDbContext db, SessionService sessions, AuditWriter audit, FieldProtector protector,
        IMemoryCache cache, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var key = ChallengeKey(input.ChallengeToken ?? "");
        var now = clock.GetUtcNow();
        if (!cache.TryGetValue<Challenge>(key, out var challenge) || challenge!.ExpiresAt <= now)
            throw ApiErrors.TotpChallengeExpired();

        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == challenge.UserId, ct);
        if (AccountPolicy.IsLocked(user.LockedUntil, now))
        {
            cache.Remove(key);
            throw ApiErrors.AccountLocked(user.LockedUntil!.Value, now);
        }
        if (!AccountState.CanSignIn(user, clock) || user.TotpSecretEnc is null)
        {
            cache.Remove(key);
            throw ApiErrors.TotpChallengeExpired();
        }

        var stepKey = $"totp-step:{user.Id}";
        var lastStep = cache.TryGetValue<long>(stepKey, out var used) ? used : long.MinValue;
        var step = Totp.Verify(protector.Unprotect(user.TotpSecretEnc), input.Code, now, lastStep);
        var device = http.DeviceName();
        if (step is null)
        {
            if (await RegisterFailureAsync(db, audit, user.Id, "wrong_totp", device, now, ct) is { } lockedUntil)
            {
                cache.Remove(key);
                throw ApiErrors.AccountLocked(lockedUntil, now);
            }
            throw ApiErrors.InvalidTotp();
        }

        cache.Set(stepKey, step.Value, TimeSpan.FromMinutes(2));
        cache.Remove(key);
        return Results.Ok(await CompleteSignInAsync(db, sessions, audit, user.Id, device, "password+totp", ct));
    }

    private static async Task<IResult> RefreshAsync(
        RefreshInput input, SystemDbContext db, SessionService sessions, AuditWriter audit, TimeProvider clock, CancellationToken ct)
    {
        var token = input.RefreshToken ?? "";
        if (!token.StartsWith(AuthTokens.RefreshPrefix, StringComparison.Ordinal)) throw ApiErrors.Unauthenticated();
        var hash = AuthTokens.Hash(token);
        var now = clock.GetUtcNow();

        var result = await db.InWriteTransactionAsync(async () =>
        {
            var session = await db.AuthSessions.FirstOrDefaultAsync(s => s.RefreshTokenHash == hash, ct);
            if (session is null)
            {
                // A rotated-out refresh token is being replayed: assume it was stolen and end the session.
                var reused = await db.AuthSessions.FirstOrDefaultAsync(s => s.PreviousRefreshTokenHash == hash, ct);
                if (reused is not null && reused.RevokedAt is null)
                {
                    sessions.Revoke(reused, "refresh_token_reuse");
                    await db.SaveChangesAsync(ct);
                    await audit.AppendAsync("session_revoked", "auth_session", reused.Id.ToString(), null,
                        new { reason = "refresh_token_reuse" }, userId: reused.UserId, ct: ct);
                }
                return null;
            }
            if (session.RevokedAt is not null || session.RefreshExpiresAt <= now) return null;

            var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == session.UserId, ct);
            if (!AccountState.CanSignIn(user, clock))
            {
                sessions.Revoke(session, "account_inactive");
                await db.SaveChangesAsync(ct);
                return null;
            }
            var tokens = sessions.Rotate(session);
            await db.SaveChangesAsync(ct);
            return SignedIn.From(tokens, user);
        }, ct);

        return result is null ? throw ApiErrors.Unauthenticated() : Results.Ok(result);
    }

    private static async Task<IResult> LogoutAsync(
        ClaimsPrincipal principal, SystemDbContext db, SessionService sessions, AuditWriter audit, HttpContext http, CancellationToken ct)
    {
        var sessionId = principal.SessionId();
        await db.InWriteTransactionAsync(async () =>
        {
            var session = await db.AuthSessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct);
            if (session is not null)
            {
                sessions.Revoke(session, "logout");
                await db.SaveChangesAsync(ct);
                await audit.AppendAsync("logout", "user", principal.RequiredUserId().ToString(), null,
                    new { device = http.DeviceName() }, userId: principal.RequiredUserId(), ct: ct);
            }
            return 0;
        }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangePasswordAsync(
        ChangePasswordInput input, ClaimsPrincipal principal, SystemDbContext db, IPasswordHasher hasher,
        SessionService sessions, AuditWriter audit, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var userId = principal.RequiredUserId();
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var now = clock.GetUtcNow();

        if (!hasher.Verify(input.CurrentPassword ?? "", user.PasswordHash))
        {
            // Counts toward the lockout so an unattended session cannot be used to guess the password.
            await RegisterFailureAsync(db, audit, userId, "wrong_current_password", http.DeviceName(), now, ct);
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["currentPassword"] = ["目前密碼不正確。"] });
        }
        var problems = AccountPolicy.CheckPassword(user.Username, input.NewPassword, input.CurrentPassword);
        if (problems.Count > 0)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["newPassword"] = problems.ToArray() });

        var newHash = hasher.Hash(input.NewPassword!);
        await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Users.FirstAsync(u => u.Id == userId, ct);
            entity.PasswordHash = newHash;
            entity.MustChangePassword = false;
            entity.UpdatedAt = now;
            entity.UpdatedBy = userId;
            entity.Version++;
            await sessions.RevokeAllAsync(userId, "password_changed", except: principal.SessionId(), ct);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("change_password", "user", userId.ToString(), null, null, userId: userId, ct: ct);
            return 0;
        }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> TotpSetupAsync(
        ClaimsPrincipal principal, SystemDbContext db, IMemoryCache cache, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == principal.RequiredUserId(), ct);
        if (user.TotpSecretEnc is not null)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["totp"] = ["已啟用雙因素驗證；如要更換，請先停用。"] });
        var secret = Totp.NewSecret();
        cache.Set($"totp-setup:{user.Id}", secret, TotpSetupLifetime);
        return Results.Ok(new TotpSetup(Base32.Encode(secret), Totp.ProvisioningUri(Core.ProductInfo.Name, user.Username, secret)));
    }

    private static async Task<IResult> TotpEnableAsync(
        TotpCodeInput input, ClaimsPrincipal principal, SystemDbContext db, FieldProtector protector, AuditWriter audit,
        IMemoryCache cache, TimeProvider clock, CancellationToken ct)
    {
        var userId = principal.RequiredUserId();
        if (!cache.TryGetValue<byte[]>($"totp-setup:{userId}", out var secret))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["code"] = ["設定已逾時，請重新開始設定雙因素驗證。"] });
        var step = Totp.Verify(secret!, input.Code, clock.GetUtcNow());
        if (step is null)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["code"] = ["驗證碼不正確，請輸入驗證器 App 目前顯示的 6 位數字。"] });

        await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Users.FirstAsync(u => u.Id == userId, ct);
            entity.TotpSecretEnc = protector.Protect(secret!);
            entity.UpdatedAt = clock.GetUtcNow();
            entity.UpdatedBy = userId;
            entity.Version++;
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("totp_enable", "user", userId.ToString(), null, null, userId: userId, ct: ct);
            return 0;
        }, ct);
        cache.Remove($"totp-setup:{userId}");
        cache.Set($"totp-step:{userId}", step.Value, TimeSpan.FromMinutes(2));
        return Results.NoContent();
    }

    private static async Task<IResult> TotpDisableAsync(
        TotpDisableInput input, ClaimsPrincipal principal, SystemDbContext db, IPasswordHasher hasher, AuditWriter audit,
        TimeProvider clock, CancellationToken ct)
    {
        var userId = principal.RequiredUserId();
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        if (!hasher.Verify(input.Password ?? "", user.PasswordHash))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["password"] = ["密碼不正確。"] });

        await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Users.FirstAsync(u => u.Id == userId, ct);
            entity.TotpSecretEnc = null;
            entity.UpdatedAt = clock.GetUtcNow();
            entity.UpdatedBy = userId;
            entity.Version++;
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("totp_disable", "user", userId.ToString(), null, null, userId: userId, ct: ct);
            return 0;
        }, ct);
        return Results.NoContent();
    }

    internal static async Task<SignedIn> CompleteSignInAsync(
        SystemDbContext db, SessionService sessions, AuditWriter audit, Guid userId, string device, string method, CancellationToken ct) =>
        await db.InWriteTransactionAsync(async () =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
            user.FailedLogins = 0;
            user.LockedUntil = null;
            var tokens = sessions.Start(user.Id, device);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("login", "user", user.Id.ToString(), null, new { method, device }, userId: user.Id, ct: ct);
            return SignedIn.From(tokens, user);
        }, ct);

    /// <summary>Counts a failed attempt; returns the lock expiry when this attempt locked the account.</summary>
    private static async Task<DateTimeOffset?> RegisterFailureAsync(
        SystemDbContext db, AuditWriter audit, Guid userId, string reason, string device, DateTimeOffset now, CancellationToken ct) =>
        await db.InWriteTransactionAsync(async () =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
            (user.FailedLogins, var lockedUntil) = AccountPolicy.RegisterFailure(user.FailedLogins, now);
            if (lockedUntil is not null) user.LockedUntil = lockedUntil;
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("login_failed", "user", userId.ToString(), null, new { reason, device }, userId: userId, ct: ct);
            if (lockedUntil is not null)
                await audit.AppendAsync("account_locked", "user", userId.ToString(), null, new { lockedUntil }, userId: userId, ct: ct);
            return lockedUntil;
        }, ct);

    private static string ChallengeKey(string token) => "totp-challenge:" + AuthTokens.Hash(token);
}

/// <summary>A real Argon2id hash used to spend the same time on unknown usernames.</summary>
internal static class DummyHash
{
    public static readonly string Value = new Argon2idPasswordHasher().Hash(Guid.NewGuid().ToString());
}

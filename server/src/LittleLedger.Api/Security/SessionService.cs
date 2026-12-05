using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Security;

public sealed record IssuedTokens(string AccessToken, DateTimeOffset AccessExpiresAt, string RefreshToken, DateTimeOffset RefreshExpiresAt);

public sealed class SessionService(SystemDbContext db, TimeProvider clock)
{
    /// <summary>Adds a session to the change tracker; the caller saves inside its transaction.</summary>
    public IssuedTokens Start(Guid userId, string device)
    {
        var now = clock.GetUtcNow();
        var tokens = NewTokens(now);
        db.AuthSessions.Add(new AuthSession
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            AccessTokenHash = AuthTokens.Hash(tokens.AccessToken),
            AccessExpiresAt = tokens.AccessExpiresAt,
            RefreshTokenHash = AuthTokens.Hash(tokens.RefreshToken),
            RefreshExpiresAt = tokens.RefreshExpiresAt,
            CreatedAt = now,
            Device = device,
        });
        return tokens;
    }

    /// <summary>Replaces both tokens. The refresh lifetime is not extended (8-hour sign-in).</summary>
    public IssuedTokens Rotate(AuthSession session)
    {
        var now = clock.GetUtcNow();
        var tokens = NewTokens(now) with { RefreshExpiresAt = session.RefreshExpiresAt };
        session.PreviousRefreshTokenHash = session.RefreshTokenHash;
        session.AccessTokenHash = AuthTokens.Hash(tokens.AccessToken);
        session.AccessExpiresAt = Min(tokens.AccessExpiresAt, session.RefreshExpiresAt);
        session.RefreshTokenHash = AuthTokens.Hash(tokens.RefreshToken);
        return tokens with { AccessExpiresAt = session.AccessExpiresAt };
    }

    public void Revoke(AuthSession session, string reason)
    {
        session.RevokedAt ??= clock.GetUtcNow();
        session.RevokedReason ??= reason;
    }

    public async Task RevokeAllAsync(Guid userId, string reason, Guid? except = null, CancellationToken ct = default)
    {
        var sessions = await db.AuthSessions.Where(s => s.UserId == userId && s.RevokedAt == null && s.Id != except).ToListAsync(ct);
        foreach (var s in sessions) Revoke(s, reason);
    }

    private static IssuedTokens NewTokens(DateTimeOffset now) => new(
        AuthTokens.New(AuthTokens.AccessPrefix), now + AccountPolicy.AccessTokenLifetime,
        AuthTokens.New(AuthTokens.RefreshPrefix), now + AccountPolicy.RefreshTokenLifetime);

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

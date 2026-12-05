using LittleLedger.Api.Features.Auth;
using LittleLedger.Api.Features.Users;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Trial;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Setup;

public sealed record SetupStatus(bool NeedsAdmin, bool HasCompany, Edition Edition);

/// <summary>
/// Setup wizard step 2 「建立系統管理員」: the very first account is created without signing
/// in, only while the system has no users at all. It is signed in straight away.
/// </summary>
public static class SetupEndpoints
{
    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/setup").WithTags("Setup").AllowAnonymous();
        group.MapGet("/status", StatusAsync);
        group.MapPost("/admin", CreateAdminAsync);
        return app;
    }

    private static async Task<IResult> StatusAsync(SystemDbContext db, IEditionProvider editions, CancellationToken ct) =>
        Results.Ok(new SetupStatus(
            !await db.Users.AnyAsync(ct),
            await db.Companies.AnyAsync(ct),
            await editions.GetCurrentEditionAsync(ct)));

    private static async Task<IResult> CreateAdminAsync(
        CreateUserInput input, SystemDbContext db, AuditWriter audit, IEditionProvider editions, IPasswordHasher hasher,
        SessionService sessions, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(ct)) throw ApiErrors.SetupCompleted();
        var (username, email) = UserEndpoints.ValidateNewUser(input);
        var passwordHash = hasher.Hash(input.Password!);
        var edition = await editions.GetCurrentEditionAsync(ct);

        var signedIn = await db.InWriteTransactionAsync(async () =>
        {
            var existing = await db.Users.CountAsync(ct);
            if (existing > 0) throw ApiErrors.SetupCompleted();
            TrialGuard.EnsureCanCreateUser(edition, existing);

            var now = clock.GetUtcNow();
            var user = new User
            {
                Id = Guid.CreateVersion7(),
                Username = username,
                DisplayName = input.DisplayName!.Trim(),
                Email = email,
                PasswordHash = passwordHash,
                MustChangePassword = false, // chosen by the person themselves
                Status = UserStatus.Active,
                CreatedAt = now,
                UpdatedAt = now,
            };
            user.CreatedBy = user.UpdatedBy = user.Id;
            db.Users.Add(user);
            var tokens = sessions.Start(user.Id, http.DeviceName());
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "user", user.Id.ToString(), null, UserDto.From(user), userId: user.Id, ct: ct);
            await audit.AppendAsync("login", "user", user.Id.ToString(), null, new { method = "setup", device = http.DeviceName() }, userId: user.Id, ct: ct);
            return SignedIn.From(tokens, user);
        }, ct);

        return Results.Created($"/api/v1/users/{signedIn.User.Id}", signedIn);
    }
}

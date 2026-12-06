using System.Text.RegularExpressions;
using LittleLedger.Api.Infrastructure;
using System.Security.Claims;
using LittleLedger.Api.Security;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Core.Licensing;
using LittleLedger.Core.Trial;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Users;

// Permissions per 04-api.md: system.update.
public static partial class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/users").WithTags("Users");
        group.MapGet("/", ListAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapPost("/", CreateAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapGet("/{id:guid}", GetAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        // Assigning a role in a company needs system.update in that company.
        group.MapPut("/{id:guid}/companies/{cid:guid}", AssignCompanyAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapPost("/{id:guid}/reset-password", ResetPasswordAsync)
            .RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapPost("/{id:guid}/unlock", UnlockAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        return app;
    }

    [GeneratedRegex("^[A-Za-z0-9._@-]{3,50}$")]
    private static partial Regex UsernamePattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    private static async Task<IResult> ListAsync(SystemDbContext db, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Include(u => u.CompanyRoles).OrderBy(u => u.Username).ToListAsync(ct);
        return Results.Ok(users.Select(UserDto.From));
    }

    private static async Task<IResult> GetAsync(Guid id, SystemDbContext db, HttpResponse response, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.CompanyRoles).FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw ApiErrors.NotFound("使用者");
        Versioning.SetETag(response, user.Version);
        return Results.Ok(UserDto.From(user));
    }

    /// <summary>Shared by POST /users and the setup wizard's first administrator.</summary>
    internal static (string Username, string? Email) ValidateNewUser(CreateUserInput input)
    {
        var username = input.Username?.Trim() ?? "";
        var v = new Validator()
            .Check(UsernamePattern().IsMatch(username), "username", "登入帳號需 3 到 50 個字元，只能使用英文字母、數字與 . _ @ -。")
            .Required(input.DisplayName, "displayName", "顯示名稱", 50)
            .Optional(input.Email, "email", "電子郵件", 200);
        var email = Validator.Clean(input.Email);
        v.Check(email is null || EmailPattern().IsMatch(email), "email", "電子郵件格式不正確，例如 name@example.com。");
        foreach (var problem in AccountPolicy.CheckPassword(username, input.Password)) v.Add("password", problem);
        v.ThrowIfInvalid();
        return (username, email);
    }

    private static async Task<IResult> CreateAsync(
        CreateUserInput input,
        ClaimsPrincipal principal,
        SystemDbContext db,
        AuditWriter audit,
        IEditionProvider editions,
        IPasswordHasher hasher,
        TimeProvider clock,
        HttpResponse response,
        CancellationToken ct)
    {
        var (username, email) = ValidateNewUser(input);

        // Hash outside the write transaction: Argon2id is deliberately slow.
        var passwordHash = hasher.Hash(input.Password!);
        var edition = await editions.GetCurrentEditionAsync(ct);
        var limits = await editions.GetLimitsAsync(ct);

        var user = await db.InWriteTransactionAsync(async () =>
        {
            // Disabled accounts still occupy a seat, so disabling cannot be used to exceed the limit.
            var users = await db.Users.CountAsync(ct);
            TrialGuard.EnsureCanCreateUser(edition, users);
            LicenseGuard.EnsureCanAddUser(limits, users);
            if (await db.Users.AnyAsync(u => u.Username == username, ct))
                throw new ValidationFailedException(new Dictionary<string, string[]>
                {
                    ["username"] = ["這個登入帳號已有人使用，請換一個。"],
                });

            var now = clock.GetUtcNow();
            var entity = new User
            {
                Id = Guid.CreateVersion7(),
                Username = username,
                DisplayName = input.DisplayName!.Trim(),
                Email = email,
                PasswordHash = passwordHash,
                MustChangePassword = true, // temporary password set by an administrator
                Status = UserStatus.Active,
                CreatedAt = now,
                CreatedBy = principal.UserId(),
                UpdatedAt = now,
                UpdatedBy = principal.UserId(),
            };
            db.Users.Add(entity);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "user", entity.Id.ToString(), null, UserDto.From(entity), userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, user.Version);
        return Results.Created($"/api/v1/users/{user.Id}", UserDto.From(user));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateUserInput input,
        ClaimsPrincipal principal,
        SystemDbContext db,
        AuditWriter audit,
        TimeProvider clock,
        HttpRequest request,
        HttpResponse response,
        CancellationToken ct)
    {
        var expectedVersion = Versioning.RequireIfMatch(request);
        var email = Validator.Clean(input.Email);
        new Validator()
            .Required(input.DisplayName, "displayName", "顯示名稱", 50)
            .Optional(input.Email, "email", "電子郵件", 200)
            .Check(email is null || EmailPattern().IsMatch(email), "email", "電子郵件格式不正確，例如 name@example.com。")
            .Check(input.Status is not null, "status", "請選擇帳號狀態。")
            .ThrowIfInvalid();

        var user = await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Users.Include(u => u.CompanyRoles).FirstOrDefaultAsync(u => u.Id == id, ct)
                         ?? throw ApiErrors.NotFound("使用者");
            if (entity.Version != expectedVersion) throw ApiErrors.VersionConflict();

            var before = UserDto.From(entity);
            entity.DisplayName = input.DisplayName!.Trim();
            entity.Email = email;
            entity.Status = input.Status!.Value;
            entity.ExpiresAt = input.ExpiresAt;
            entity.UpdatedAt = clock.GetUtcNow();
            entity.UpdatedBy = principal.UserId();
            entity.Version++;
            await db.SaveChangesAsync(ct);
            if (entity.Status != UserStatus.Active)
                await AdministratorGuard.EnsureCompaniesKeepAdministratorAsync(db, entity.CompanyRoles.Select(r => r.CompanyId), ct);
            await audit.AppendAsync("update", "user", id.ToString(), before, UserDto.From(entity), userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, user.Version);
        return Results.Ok(UserDto.From(user));
    }

    /// <summary>
    /// Creates or replaces the user's role and data scope in one company. When the
    /// assignment already exists the request must carry If-Match with its version.
    /// </summary>
    private static async Task<IResult> AssignCompanyAsync(
        Guid id,
        Guid cid,
        CompanyRoleInput input,
        ClaimsPrincipal principal,
        SystemDbContext db,
        AuditWriter audit,
        TimeProvider clock,
        HttpRequest request,
        HttpResponse response,
        CancellationToken ct)
    {
        new Validator()
            .Check(input.RoleId is not null, "roleId", "請選擇角色。")
            .Check(input.ApproveLimit is null or >= 0, "approveLimit", "單筆審核上限不可為負數；不限金額請留空。")
            .Check(input.ApproveLimit is null || decimal.Round(input.ApproveLimit.Value, 2) == input.ApproveLimit, "approveLimit", "金額最多到小數點後 2 位。")
            .ThrowIfInvalid();

        var assignment = await db.InWriteTransactionAsync(async () =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == id, ct)) throw ApiErrors.NotFound("使用者");
            if (!await db.Companies.AnyAsync(c => c.Id == cid, ct)) throw ApiErrors.NotFound("公司");
            if (!await db.Roles.AnyAsync(r => r.Id == input.RoleId, ct))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["roleId"] = ["找不到這個角色，請重新選擇。"] });

            var now = clock.GetUtcNow();
            var entity = await db.UserCompanyRoles.FirstOrDefaultAsync(r => r.UserId == id && r.CompanyId == cid, ct);
            CompanyRoleDto? before = null;
            if (entity is null)
            {
                entity = new UserCompanyRole { UserId = id, CompanyId = cid, CreatedAt = now, CreatedBy = principal.UserId() };
                db.UserCompanyRoles.Add(entity);
            }
            else
            {
                if (entity.Version != Versioning.RequireIfMatch(request)) throw ApiErrors.VersionConflict();
                before = CompanyRoleDto.From(entity);
                entity.Version++;
            }

            entity.RoleId = input.RoleId!.Value;
            entity.DeptScope = Scope.Write(input.DeptScope);
            entity.WarehouseScope = Scope.Write(input.WarehouseScope);
            entity.ApproveLimit = input.ApproveLimit;
            entity.CanViewSensitive = input.CanViewSensitive ?? false;
            entity.UpdatedAt = now;
            entity.UpdatedBy = principal.UserId();
            await db.SaveChangesAsync(ct);
            await AdministratorGuard.EnsureCompaniesKeepAdministratorAsync(db, [cid], ct);
            await audit.AppendAsync(before is null ? "create" : "update", "user_company_role", $"{id}/{cid}",
                before, CompanyRoleDto.From(entity), companyId: cid, userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, assignment.Version);
        return Results.Ok(CompanyRoleDto.From(assignment));
    }

    /// <summary>
    /// Sets a temporary password chosen by the administrator: the user must change it at the
    /// next sign-in, every existing session ends and any lockout is cleared.
    /// </summary>
    private static async Task<IResult> ResetPasswordAsync(
        Guid id, ResetPasswordInput input, ClaimsPrincipal principal, SystemDbContext db, IPasswordHasher hasher,
        SessionService sessions, AuditWriter audit, TimeProvider clock, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw ApiErrors.NotFound("使用者");
        var problems = AccountPolicy.CheckPassword(user.Username, input.TemporaryPassword);
        if (problems.Count > 0)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["temporaryPassword"] = problems.ToArray() });
        var hash = hasher.Hash(input.TemporaryPassword!);

        await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Users.FirstAsync(u => u.Id == id, ct);
            entity.PasswordHash = hash;
            entity.MustChangePassword = true;
            entity.FailedLogins = 0;
            entity.LockedUntil = null;
            entity.UpdatedAt = clock.GetUtcNow();
            entity.UpdatedBy = principal.UserId();
            entity.Version++;
            await sessions.RevokeAllAsync(id, "password_reset", ct: ct);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("reset_password", "user", id.ToString(), null, null, userId: principal.UserId(), ct: ct);
            return 0;
        }, ct);
        return Results.NoContent();
    }

    /// <summary>Clears a lockout before the 15 minutes are up.</summary>
    private static async Task<IResult> UnlockAsync(
        Guid id, ClaimsPrincipal principal, SystemDbContext db, AuditWriter audit, CancellationToken ct)
    {
        await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw ApiErrors.NotFound("使用者");
            var before = new { entity.FailedLogins, entity.LockedUntil };
            entity.FailedLogins = 0;
            entity.LockedUntil = null;
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("unlock", "user", id.ToString(), before, null, userId: principal.UserId(), ct: ct);
            return 0;
        }, ct);
        return Results.NoContent();
    }
}

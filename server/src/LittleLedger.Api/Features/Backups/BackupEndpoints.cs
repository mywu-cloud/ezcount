using System.Security.Claims;
using LittleLedger.Api.Features.Companies;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Backup;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Backups;

public sealed record BackupDto(Guid Id, DateTimeOffset CreatedAt, BackupKind Kind, string FileName, long SizeBytes, string AppVersion)
{
    public static BackupDto From(BackupRecord r) => new(r.Id, r.CreatedAt, r.Kind, r.FileName, r.SizeBytes, r.AppVersion);
}

public sealed record BackupSettingsDto(bool PasswordSet, bool ScheduleEnabled, DateTimeOffset? LastBackupAt, string Folder);

public sealed record BackupSettingsInput(string? Password, bool? ScheduleEnabled);

public sealed record RestoreInput(bool? Confirm);

public sealed record SandboxResult(Guid SandboxCompanyId, string Name);

public sealed record RestoreResult(Guid PreRestoreBackupId);

/// <summary>The imported backup and the company name stored in it (null for backups made before names were kept).</summary>
public sealed record ImportResult(BackupDto Backup, string? SourceCompany);

/// <summary>Backups per company (04-api.md 備份, system.update). Sandboxes cannot be backed up or changed.</summary>
public static class BackupEndpoints
{
    public static IEndpointRouteBuilder MapBackupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/companies/{cid:guid}").WithTags("Backups");
        group.MapGet("/backup-settings", GetSettingsAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapPut("/backup-settings", PutSettingsAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapGet("/backups", ListAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapPost("/backups", CreateAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapPost("/backups/import", ImportAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapGet("/backups/{id:guid}/file", DownloadAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapPost("/backups/{id:guid}/restore-sandbox", RestoreSandboxAsync).RequirePermission(Modules.System, PermissionAction.Update);
        group.MapPost("/backups/{id:guid}/restore", RestoreAsync).RequirePermission(Modules.System, PermissionAction.Update);
        // A new computer: a company made from a backup file (the setup wizard's 「從備份檔還原」).
        app.MapPost("/api/v1/companies/import", CreateFromBackupAsync).WithTags("Backups")
            .RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany, allowWhenNoCompanies: true);
        return app;
    }

    /// <summary>multipart: <c>file</c> (.llbak) and <c>password</c> (the backup password it was made with).</summary>
    private static async Task<(Stream File, string? Password)> ReadUploadAsync(HttpRequest request, CancellationToken ct)
    {
        var form = request.HasFormContentType ? await request.ReadFormAsync(ct) : null;
        var file = form?.Files["file"];
        if (file is null || file.Length == 0)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["file"] = ["請選擇備份檔（.llbak）。"] });
        return (file.OpenReadStream(), form!["password"].ToString());
    }

    private static async Task<IResult> ImportAsync(Guid cid, HttpRequest request, ClaimsPrincipal principal, BackupService backups, CancellationToken ct)
    {
        var (file, password) = await ReadUploadAsync(request, ct);
        await using (file)
        {
            var (record, source) = await backups.ImportAsync(cid, file, password, principal.UserId(), ct);
            return Results.Created($"/api/v1/companies/{cid}/backups/{record.Id}", new ImportResult(BackupDto.From(record), source));
        }
    }

    private static async Task<IResult> CreateFromBackupAsync(
        HttpRequest request, ClaimsPrincipal principal, BackupService backups, IEditionProvider editions, HttpResponse response, CancellationToken ct)
    {
        var (file, password) = await ReadUploadAsync(request, ct);
        await using (file)
        {
            var company = await backups.CreateCompanyFromBackupAsync(file, password, principal.RequiredUserId(),
                await editions.GetCurrentEditionAsync(ct), await editions.GetLimitsAsync(ct), ct);
            Versioning.SetETag(response, company.Version);
            return Results.Created($"/api/v1/companies/{company.Id}", CompanyDto.From(company));
        }
    }

    private static async Task<IResult> GetSettingsAsync(Guid cid, SystemDbContext db, Data.StorageOptions storage, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        var last = await db.Backups.Where(b => b.CompanyId == cid).OrderByDescending(b => b.CreatedAt).Select(b => (DateTimeOffset?)b.CreatedAt).FirstOrDefaultAsync(ct);
        return Results.Ok(new BackupSettingsDto(company.BackupKeyId is not null, company.BackupScheduleEnabled, last, storage.BackupDirectory(cid)));
    }

    private static async Task<IResult> PutSettingsAsync(
        Guid cid, BackupSettingsInput input, ClaimsPrincipal principal, SystemDbContext db, BackupService backups, AuditWriter audit,
        Data.StorageOptions storage, CancellationToken ct)
    {
        await CompanyGuard.EnsureWritableAsync(db, cid, ct);
        var v = new Validator();
        if (input.Password is not null)
            foreach (var problem in AccountPolicy.CheckPassword("", input.Password)) v.Add("password", problem.Replace("密碼", "備份密碼"));
        v.ThrowIfInvalid();

        await db.InWriteTransactionAsync(async () =>
        {
            var company = await db.Companies.FirstAsync(c => c.Id == cid, ct);
            var before = new { passwordSet = company.BackupKeyId is not null, company.BackupScheduleEnabled };
            if (input.Password is not null) await backups.SetPasswordAsync(cid, input.Password, ct);
            if (input.ScheduleEnabled is not null) company.BackupScheduleEnabled = input.ScheduleEnabled.Value;
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "backup_settings", cid.ToString(), before,
                new { passwordSet = company.BackupKeyId is not null, passwordChanged = input.Password is not null, company.BackupScheduleEnabled },
                companyId: cid, userId: principal.UserId(), ct: ct);
            return 0;
        }, ct);
        return await GetSettingsAsync(cid, db, storage, ct);
    }

    private static async Task<IResult> ListAsync(Guid cid, SystemDbContext db, CancellationToken ct)
    {
        var list = await db.Backups.AsNoTracking().Where(b => b.CompanyId == cid).ToListAsync(ct);
        return Results.Ok(list.OrderByDescending(b => b.CreatedAt).Select(BackupDto.From));
    }

    private static async Task<IResult> CreateAsync(Guid cid, ClaimsPrincipal principal, BackupService backups, CancellationToken ct)
    {
        var record = await backups.CreateAsync(cid, BackupKind.Manual, principal.UserId(), ct);
        return Results.Created($"/api/v1/companies/{cid}/backups/{record.Id}", BackupDto.From(record));
    }

    /// <summary>
    /// The encrypted .llbak itself, to keep a copy on a USB drive or NAS (02-architecture 異地備份). It stays
    /// encrypted with the backup password; downloading is an export and is audited.
    /// </summary>
    private static async Task<IResult> DownloadAsync(Guid cid, Guid id, ClaimsPrincipal principal, SystemDbContext db, AuditWriter audit,
        Data.StorageOptions storage, CancellationToken ct)
    {
        var record = await db.Backups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id && b.CompanyId == cid, ct) ?? throw ApiErrors.NotFound("備份");
        var path = Path.Combine(storage.BackupDirectory(cid), record.FileName);
        if (!File.Exists(path))
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_FILE_MISSING", "找不到備份檔",
                $"備份檔 {record.FileName} 已不在備份資料夾中，可能被移動或刪除。");
        await db.InWriteTransactionAsync(async () =>
        {
            await audit.AppendAsync("export", "backup", record.Id.ToString(), null,
                new { record.FileName, record.SizeBytes, record.Kind }, companyId: cid, userId: principal.UserId(), ct: ct);
            return 0;
        }, ct);
        return Results.File(path, "application/octet-stream", record.FileName);
    }

    private static async Task<IResult> RestoreSandboxAsync(Guid cid, Guid id, ClaimsPrincipal principal, BackupService backups, CancellationToken ct)
    {
        var sandbox = await backups.RestoreToSandboxAsync(cid, id, principal.RequiredUserId(), ct);
        return Results.Created($"/api/v1/companies/{sandbox.Id}", new SandboxResult(sandbox.Id, sandbox.Name));
    }

    private static async Task<IResult> RestoreAsync(Guid cid, Guid id, RestoreInput input, ClaimsPrincipal principal, BackupService backups, CancellationToken ct)
    {
        new Validator()
            .Check(input.Confirm == true, "confirm", "還原會以備份內容取代目前的帳套資料（會先自動備份目前資料）。請勾選確認後再送出。")
            .ThrowIfInvalid();
        var safety = await backups.RestoreAsync(cid, id, principal.RequiredUserId(), ct);
        return Results.Ok(new RestoreResult(safety.Id));
    }
}

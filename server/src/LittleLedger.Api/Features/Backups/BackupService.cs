using System.Security.Cryptography;
using LittleLedger.Api.Features.Companies;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core;
using LittleLedger.Core.Backup;
using LittleLedger.Core.Domain;
using LittleLedger.Data;
using LittleLedger.Data.Backup;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Backups;

/// <summary>
/// Backups of one company's book: create (manual, scheduled, pre-restore), retention,
/// restore into a read-only sandbox company, and restore over the real book.
/// </summary>
public sealed class BackupService(
    SystemDbContext db, CompanyBooks books, IKeyStore keys, StorageOptions storage, AuditWriter audit, TimeProvider clock,
    ILogger<BackupService> logger)
{
    public static string KeyName(Guid companyId, string keyId) => $"backup-{companyId:N}-{keyId}";

    // ---------- password ----------

    public async Task SetPasswordAsync(Guid cid, string password, CancellationToken ct)
    {
        var key = BackupKey.FromPassword(password);
        keys.Set(KeyName(cid, key.KeyId), key.ToStored()); // old keys stay: older backups remain restorable
        var company = await db.Companies.FirstAsync(c => c.Id == cid, ct);
        company.BackupKeyId = key.KeyId;
    }

    private BackupKey KeyFor(Guid cid, string keyId) =>
        BackupKey.FromStored(keys.Get(KeyName(cid, keyId)) ?? throw new ApiException(StatusCodes.Status409Conflict,
            "BACKUP_KEY_MISSING", "找不到備份金鑰", "這份備份的加密金鑰不在這台電腦上，無法在此還原。"));

    // ---------- create ----------

    public async Task<BackupRecord> CreateAsync(Guid cid, BackupKind kind, Guid? userId, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (company.SandboxOf is not null) throw CompanyGuard.SandboxReadOnly();
        if (company.BackupKeyId is null)
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_PASSWORD_NOT_SET", "尚未設定備份密碼",
                "備份檔會用備份密碼加密。請先到「系統管理 > 備份」設定備份密碼，並妥善保管：忘記密碼就無法在其他電腦還原。");
        var key = KeyFor(cid, company.BackupKeyId);

        // Make sure the book exists and is migrated before copying it.
        await (await books.OpenAsync(cid, company.DbLocation, ct)).DisposeAsync();

        var now = clock.GetUtcNow();
        var id = Guid.CreateVersion7();
        var dir = storage.BackupDirectory(cid);
        Directory.CreateDirectory(dir);
        var local = TimeZoneInfo.ConvertTime(now, BackupPolicy.Taipei);
        var fileName = $"{local:yyyyMMdd-HHmmss}-{SnakeCase.Of(kind)}-{id.ToString("N")[^8..]}.llbak"; // random part of the v7 id
        var archive = Path.Combine(dir, fileName);

        using var temp = new TempFolder(storage);
        var plain = temp.File("book.db");
        BookFiles.Export(Path.GetFullPath(company.DbLocation), books.GetKey(cid), plain, null);
        var schema = SchemaVersionOf(plain);
        BackupArchive.Write(plain, archive, key, cid, now, kind, ProductInfo.Version, schema);

        var record = new BackupRecord
        {
            Id = id,
            CompanyId = cid,
            CreatedAt = now,
            CreatedBy = userId,
            Kind = kind,
            FileName = fileName,
            SizeBytes = new FileInfo(archive).Length,
            Sha256 = await HashAsync(archive, ct),
            KeyId = key.KeyId,
            SchemaVersion = schema,
            AppVersion = ProductInfo.Version,
        };
        try
        {
            await db.InWriteTransactionAsync(async () =>
            {
                db.Backups.Add(record);
                await db.SaveChangesAsync(ct);
                await audit.AppendAsync("backup", "backup", id.ToString(), null,
                    new { kind = SnakeCase.Of(kind), record.FileName, record.SizeBytes, record.Sha256 }, companyId: cid, userId: userId, ct: ct);
                return 0;
            }, ct);
        }
        catch
        {
            File.Delete(archive);
            throw;
        }

        if (kind == BackupKind.Scheduled) await ApplyRetentionAsync(cid, ct);
        return record;
    }

    private async Task ApplyRetentionAsync(Guid cid, CancellationToken ct)
    {
        var all = await db.Backups.Where(b => b.CompanyId == cid).ToListAsync(ct);
        var doomed = BackupPolicy.SelectForDeletion(all.Select(b => new BackupInfo(b.Id, b.CreatedAt, b.Kind)), clock.GetUtcNow()).ToHashSet();
        if (doomed.Count == 0) return;
        var records = all.Where(b => doomed.Contains(b.Id)).ToList();
        await db.InWriteTransactionAsync(async () =>
        {
            db.Backups.RemoveRange(records);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("delete", "backup", null, new { files = records.Select(r => r.FileName) }, new { reason = "retention" },
                companyId: cid, ct: ct);
            return 0;
        }, ct);
        foreach (var r in records)
        {
            var path = Path.Combine(storage.BackupDirectory(cid), r.FileName);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ---------- restore ----------

    /// <summary>
    /// Restores a backup into a read-only sandbox company (replacing an earlier sandbox of the
    /// same company), so the data can be checked without touching the real book.
    /// </summary>
    public async Task<Company> RestoreToSandboxAsync(Guid cid, Guid backupId, Guid userId, CancellationToken ct)
    {
        var (company, record) = await LoadAsync(cid, backupId, ct);
        using var temp = new TempFolder(storage);
        var plain = ExtractChecked(cid, record, temp);

        var sandboxId = Guid.CreateVersion7();
        var sandboxPath = storage.CompanyBookPath(sandboxId);
        Directory.CreateDirectory(Path.GetDirectoryName(sandboxPath)!);
        BookFiles.Export(plain, null, sandboxPath, books.GetOrCreateKey(sandboxId));

        var restoredAt = TimeZoneInfo.ConvertTime(record.CreatedAt, BackupPolicy.Taipei);
        var label = $"（沙盒 {restoredAt.Year - 1911}/{restoredAt:MM/dd HH:mm}）";
        var now = clock.GetUtcNow();
        var sandbox = new Company
        {
            Id = sandboxId,
            Name = company.Name.Length + label.Length > 100 ? company.Name[..(100 - label.Length)] + label : company.Name + label,
            ShortName = "沙盒",
            TaxId = company.TaxId,
            TaxRegNo = company.TaxRegNo,
            OrgType = company.OrgType,
            VatType = company.VatType,
            OwnerName = company.OwnerName,
            Phone = company.Phone,
            Address = company.Address,
            FiscalStartMonth = company.FiscalStartMonth,
            StartPeriod = company.StartPeriod,
            Edition = company.Edition,
            DbLocation = sandboxPath,
            SandboxOf = cid,
            BackupScheduleEnabled = false,
            EnforceSeparationOfDuties = company.EnforceSeparationOfDuties,
            CreatedAt = now,
            CreatedBy = userId,
            UpdatedAt = now,
            UpdatedBy = userId,
        };

        List<Company> previous = [];
        try
        {
            await db.InWriteTransactionAsync(async () =>
            {
                previous = await db.Companies.Where(c => c.SandboxOf == cid).ToListAsync(ct);
                var previousIds = previous.Select(p => p.Id).ToList();
                db.UserCompanyRoles.RemoveRange(await db.UserCompanyRoles.Where(r => previousIds.Contains(r.CompanyId)).ToListAsync(ct));
                db.Companies.RemoveRange(previous);

                db.Companies.Add(sandbox);
                // Same people, same roles as the real company.
                var roles = await db.UserCompanyRoles.AsNoTracking().Where(r => r.CompanyId == cid).ToListAsync(ct);
                db.UserCompanyRoles.AddRange(roles.Select(r => new UserCompanyRole
                {
                    UserId = r.UserId, CompanyId = sandboxId, RoleId = r.RoleId, DeptScope = r.DeptScope, WarehouseScope = r.WarehouseScope,
                    ApproveLimit = r.ApproveLimit, CanViewSensitive = r.CanViewSensitive, CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId,
                }));
                await db.SaveChangesAsync(ct);
                await audit.AppendAsync("restore_sandbox", "backup", backupId.ToString(), null,
                    new { sandboxCompanyId = sandboxId, record.FileName }, companyId: cid, userId: userId, ct: ct);
                return 0;
            }, ct);
        }
        catch
        {
            books.DeleteBook(sandboxId, sandboxPath);
            throw;
        }

        foreach (var old in previous)
        {
            try { books.DeleteBook(old.Id, old.DbLocation); }
            catch (IOException e) { logger.LogWarning(e, "Could not delete old sandbox book {Path}", old.DbLocation); }
        }
        return sandbox;
    }

    /// <summary>
    /// Replaces the real book with the backup. A pre-restore backup of the current book is
    /// taken first, so the restore itself can be undone.
    /// </summary>
    public async Task<BackupRecord> RestoreAsync(Guid cid, Guid backupId, Guid userId, CancellationToken ct)
    {
        var (company, record) = await LoadAsync(cid, backupId, ct);
        using var temp = new TempFolder(storage);
        var plain = ExtractChecked(cid, record, temp);

        var safety = await CreateAsync(cid, BackupKind.PreRestore, userId, ct);

        var bookPath = Path.GetFullPath(company.DbLocation);
        var staged = bookPath + ".restoring";
        BookFiles.Export(plain, null, staged, books.GetKey(cid));
        await db.InWriteTransactionAsync(async () =>
        {
            await audit.AppendAsync("restore", "backup", backupId.ToString(), null,
                new { record.FileName, preRestoreBackupId = safety.Id }, companyId: cid, userId: userId, ct: ct);
            books.Invalidate(bookPath);
            BookFiles.Replace(staged, bookPath);
            return 0;
        }, ct);
        return safety;
    }

    private async Task<(Company Company, BackupRecord Record)> LoadAsync(Guid cid, Guid backupId, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (company.SandboxOf is not null) throw CompanyGuard.SandboxReadOnly();
        var record = await db.Backups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == backupId && b.CompanyId == cid, ct)
                     ?? throw ApiErrors.NotFound("備份");
        return (company, record);
    }

    /// <summary>Verifies the file hash, decrypts it and refuses books from a newer program version.</summary>
    private string ExtractChecked(Guid cid, BackupRecord record, TempFolder temp)
    {
        var archive = Path.Combine(storage.BackupDirectory(cid), record.FileName);
        if (!File.Exists(archive))
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_FILE_MISSING", "找不到備份檔",
                $"備份檔 {record.FileName} 已不在備份資料夾中，可能被移動或刪除。請放回原位後再試。");
        if (HashAsync(archive, CancellationToken.None).GetAwaiter().GetResult() != record.Sha256)
            throw BackupCorrupt();

        var plain = temp.File("restore.db");
        try
        {
            BackupArchive.Extract(archive, KeyFor(cid, record.KeyId), plain);
        }
        catch (BackupFormatException)
        {
            throw BackupCorrupt();
        }
        var known = CompanyBooks.KnownMigrations;
        var schema = SchemaVersionOf(plain);
        if (schema.Length > 0 && !known.Contains(schema))
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_TOO_NEW", "備份來自較新版本",
                "這份備份由較新版的小帳房建立，請先更新程式再還原。");
        return plain;
    }

    private static ApiException BackupCorrupt() =>
        new(StatusCodes.Status409Conflict, "BACKUP_CORRUPT", "備份檔已損壞",
            "備份檔內容與建立時不符，可能已損壞或被修改，無法還原。請改用其他日期的備份。");

    private static string SchemaVersionOf(string plaintextBook)
    {
        SqliteSetup.EnsureInitialized();
        using var conn = new SqliteConnection($"Data Source={plaintextBook};Mode=ReadOnly;Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
        return cmd.ExecuteScalar() as string ?? "";
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
    }

    /// <summary>Scratch folder for plaintext copies; always deleted.</summary>
    private sealed class TempFolder : IDisposable
    {
        private readonly string _path;

        public TempFolder(StorageOptions storage)
        {
            _path = Path.Combine(storage.TempDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_path);
        }

        public string File(string name) => Path.Combine(_path, name);

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
